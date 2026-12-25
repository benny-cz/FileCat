using System.Security.Principal;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.State;
using FileCat.Platform.Windows;
using Microsoft.Win32;

namespace FileCat.App.Tests;

[Collection("Shared theme state")]
public sealed class RememberedAdministratorTransferTests
{
    [Fact]
    public void Normal_session_cannot_open_or_create_administrator_transfer_storage()
    {
        if (!OperatingSystem.IsWindows() || WindowsTokenAuthority.IsHighIntegrity) return;
        var registry = new AdministratorTransferRegistry(@"SOFTWARE\FileCat.TransferTests." + Guid.NewGuid().ToString("N"));
        Assert.Throws<UnauthorizedAccessException>(() => registry.Read("scope", 10));
        Assert.Throws<UnauthorizedAccessException>(() => registry.Save("scope", "data", 10));
        Assert.Throws<UnauthorizedAccessException>(() => registry.Forget("scope"));
    }

    [AvaloniaFact]
    public async Task Genuine_high_token_remembers_appearance_and_local_workspace_across_startups()
    {
        if (!OperatingSystem.IsWindows() || !WindowsTokenAuthority.IsHighIntegrity)
            Assert.Skip("Run in a high-integrity Windows test process.");
        string previousTheme = ThemeManager.RequestedName;
        var platform = ThemeManager.Platform;
        string root = Path.Combine(Path.GetTempPath(), "filecat-remembered-transfer-" + Guid.NewGuid().ToString("N"));
        string keyName = @"SOFTWARE\FileCat.TransferTests." + Guid.NewGuid().ToString("N");
        var store = new AdministratorTransferRegistry(keyName);
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        try
        {
            var paths = AppPaths.Resolve("Work", overrideRoot: root);
            string local = Directory.CreateDirectory(Path.Combine(root, "local-folder")).FullName;
            const string primary = """{"SchemaVersion":1,"Theme":"ClassicDark","Editor":{"Executable":"normal-only.exe"}}""";
            const string workspace = """{"SchemaVersion":1,"Name":"normal-only"}""";
            File.WriteAllText(paths.SettingsFile, primary);
            File.WriteAllText(paths.SettingsFile + ".bak", primary);
            File.WriteAllText(paths.WorkspaceFile, workspace);
            File.WriteAllText(paths.WorkspaceFile + ".bak", workspace);
            var packet = new WorkspaceTransfer([new([local], 0, null)], new(0, false, 1, []), 0);
            var sourceAppearance = new AppSettings { Theme = "Terminal", FontSize = 17, FontFamily = "Consolas" };
            sourceAppearance.Appearance.ContentFontFamily = "Consolas";
            sourceAppearance.Appearance.PresetOverrides["Classic"] = new() { ["TextArchive"] = "#123456" };
            sourceAppearance.Appearance.HighlightRules.Add(new PanelHighlightRule
            {
                Id = "rule-" + new string('a', 32), Name = "Reports", Glob = "*.log", NameColor = "#123456",
            });
            var appearance = AppearanceTransferV2.Capture(sourceAppearance);
            var first = AppServices.CreateForPathsWithAdministratorRegistry(paths, store);
            var firstVm = new MainViewModel(first);
            var window = new MainWindow(firstVm, null) { Width = 1200, Height = 800 };
            string rememberedWorkspace;
            try
            {
                Assert.Equal("System", first.Settings.Theme);
                Assert.Null(first.AdministratorTransfers!.LoadWorkspace());
                ThemeManager.Platform = () => null;
                ThemeManager.Apply(first.Settings.Theme);
                firstVm.Initialize(null);
                window.Show();
                var originalPanels = firstVm.Workspace.Panels.Select(panel => panel.Id).ToArray();
                void FailTerminalRefresh()
                {
                    if (ThemeManager.Current == ThemePalette.Terminal) throw new InvalidOperationException("Injected appearance refresh failure.");
                }
                ThemeManager.ThemeChanged += FailTerminalRefresh;
                try { Assert.False(await firstVm.UseTransferredWorkspaceAsync(packet, remember: false, appearance)); }
                finally { ThemeManager.ThemeChanged -= FailTerminalRefresh; }
                Assert.Equal(originalPanels, firstVm.Workspace.Panels.Select(panel => panel.Id));
                Assert.Equal("System", first.Settings.Theme);
                Assert.Equal("System", ThemeManager.RequestedName);
                Assert.Null(first.AdministratorTransfers.ReadSnapshot());

                string text = new CombinedTransfer(appearance, packet).Encode();
                await ApplyCombinedAsync(firstVm, window, text, sessionOnly: true);
                Assert.Equal("Terminal", first.Settings.Theme);
                Assert.Same(ThemePalette.Terminal, ThemeManager.Current);
                Assert.Equal(local, firstVm.Workspace.ActivePanel?.ActiveTab?.Location?.Path);
                Assert.Null(first.AdministratorTransfers!.ReadSnapshot());

                // The default confirmation alone remembers both for the next elevated launch.
                await ApplyCombinedAsync(firstVm, window, text, sessionOnly: false);
                var remembered = first.AdministratorTransfers!.ReadSnapshot();
                Assert.Equal(appearance.Encode(), remembered?.Appearance);
                rememberedWorkspace = Assert.IsType<string>(remembered?.Workspace);
                var savedWorkspace = Assert.IsType<WorkspaceTransfer>(WorkspaceTransfer.Decode(rememberedWorkspace));
                Assert.Equal(local, Assert.Single(Assert.Single(savedWorkspace.Panels).Folders));
                Assert.NotNull(savedWorkspace.ColumnProfiles);
                Assert.Equal("Terminal", first.Settings.Theme);
                Assert.Equal(local, firstVm.Workspace.ActivePanel?.ActiveTab?.Location?.Path);
            }
            finally { AccessibilityTests.Close(first, window, Path.Combine(root, "window")); }
            using (var reopened = AppServices.CreateForPathsWithAdministratorRegistry(paths, store))
            {
                Assert.Equal("Terminal", reopened.Settings.Theme);
                Assert.Equal(17, reopened.Settings.FontSize);
                Assert.Equal("Consolas", reopened.Settings.FontFamily);
                Assert.Equal("Consolas", reopened.Settings.Appearance.ContentFontFamily);
                Assert.Equal("#123456", reopened.Settings.Appearance.PresetOverrides["Classic"]["TextArchive"]);
                Assert.Equal("*.log", reopened.Settings.Appearance.HighlightRules.Single().Glob);
                Assert.Null(reopened.Settings.Editor);
                var vm = new MainViewModel(reopened);
                using var prepared = vm.PrepareRememberedWorkspace();
                Assert.Equal(local, Assert.Single(Assert.Single(prepared!.State.Panels).Tabs).Location?.Path);
                Assert.Equal(0, prepared.Skipped);
                reopened.SaveSettings();
            }
            using (var other = AppServices.CreateForPathsWithAdministratorRegistry(AppPaths.Resolve("Other", overrideRoot: root), store))
            {
                Assert.Equal("System", other.Settings.Theme);
                Assert.Null(other.AdministratorTransfers!.LoadWorkspace());
            }
            var withData = AppPaths.Resolve("Work", dataRoot: Path.Combine(root, "data"));
            using (var isolated = AppServices.CreateForPathsWithAdministratorRegistry(withData, store))
                Assert.Null(isolated.AdministratorTransfers);
            using var identity = WindowsIdentity.GetCurrent();
            string otherAccount = AdministratorTransferPreferences.ProfileScope("S-1-5-21-7-7-7-1001", paths.SettingsDirectory);
            string scope = AdministratorTransferPreferences.ProfileScope(identity.User!.Value, paths.SettingsDirectory);
            Assert.NotEqual(scope, otherAccount);
            Assert.Null(new AdministratorTransferPreferences(store, otherAccount).ReadSnapshot());
            Assert.Null(store.Read(scope + ".appearance", AppearanceTransferV1.MaxCharacters));
            Assert.Null(store.Read(scope + ".workspace", WorkspaceTransfer.MaxCharacters));

            // A single-option update retains the other half of an existing pair.
            var pair = AdministratorTransferPreferences.ForProfile(paths, store)!;
            var classic = AppearanceTransferV1.Capture(new AppSettings { Theme = "ClassicDark" }, ThemeManager.Names);
            pair.RememberAppearance(classic);
            Assert.Equal(rememberedWorkspace, pair.LoadWorkspace()?.Encode());
            pair.RememberWorkspace(packet);
            Assert.Equal(classic.Encode(), pair.ReadSnapshot()?.Appearance);

            // Existing separately stored preferences remain readable and migrate together on update.
            var legacyPaths = AppPaths.Resolve("Legacy", overrideRoot: root);
            string legacyScope = AdministratorTransferPreferences.ProfileScope(identity.User!.Value, legacyPaths.SettingsDirectory);
            var legacyAppearance = AppearanceTransferV1.Capture(new AppSettings { Theme = "Terminal", FontSize = 17 }, ThemeManager.Names);
            store.Save(legacyScope + ".appearance", legacyAppearance.Encode(), AppearanceTransferV1.MaxCharacters);
            store.Save(legacyScope + ".workspace", packet.Encode(), WorkspaceTransfer.MaxCharacters);
            using (var legacy = AppServices.CreateForPathsWithAdministratorRegistry(legacyPaths, store))
            {
                Assert.Equal("Terminal", legacy.Settings.Theme);
                Assert.Equal(packet.Encode(), legacy.RememberedAdministratorWorkspace?.Encode());
                Assert.Null(legacy.AdministratorTransfers!.ReadSnapshot());
                legacy.AdministratorTransfers.RememberAppearance(classic);
                Assert.Equal(packet.Encode(), legacy.AdministratorTransfers.ReadSnapshot()?.Workspace);
                legacy.AdministratorTransfers.Forget();
                Assert.Null(legacy.AdministratorTransfers.LoadWorkspace());
            }
            AdministratorTransferPreferences.ForProfile(paths, store)!.Forget();
            using var reset = AppServices.CreateForPathsWithAdministratorRegistry(paths, store);
            Assert.Equal("System", reset.Settings.Theme);
            Assert.Null(reset.AdministratorTransfers!.LoadWorkspace());
            Assert.Equal(primary, File.ReadAllText(paths.SettingsFile));
            Assert.Equal(primary, File.ReadAllText(paths.SettingsFile + ".bak"));
            Assert.Equal(workspace, File.ReadAllText(paths.WorkspaceFile));
            Assert.Equal(workspace, File.ReadAllText(paths.WorkspaceFile + ".bak"));
        }
        finally
        {
            ThemeManager.Platform = platform;
            ThemeManager.Apply(previousTheme);
            machine.DeleteSubKeyTree(keyName, throwOnMissingSubKey: false);
            FileCat.Tests.TestCleanup.DeleteTree(root);
        }
    }

    [Fact]
    public void Genuine_high_token_refuses_an_existing_registry_key_with_inherited_permissions()
    {
        if (!OperatingSystem.IsWindows() || !WindowsTokenAuthority.IsHighIntegrity)
            Assert.Skip("Run in a high-integrity Windows test process.");
        string name = @"SOFTWARE\FileCat.TransferTests." + Guid.NewGuid().ToString("N");
        var store = new AdministratorTransferRegistry(name);
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        try
        {
            using (var key = machine.CreateSubKey(name)) key.SetValue("scope", "value");
            Assert.Throws<UnauthorizedAccessException>(() => store.Read("scope", 10));
            Assert.Throws<UnauthorizedAccessException>(() => store.Save("scope", "value", 10));
        }
        finally { machine.DeleteSubKeyTree(name, throwOnMissingSubKey: false); }
    }

    private static async Task ApplyCombinedAsync(MainViewModel vm, Window window, string text, bool sessionOnly)
    {
        var settings = SettingsDialog.ShowAsync(vm);
        Click(SettingsMsg.CopyBetweenSessions);
        Click("Use copied appearance and workspace");
        window.GetVisualDescendants().OfType<TextBox>()
            .Single(box => AutomationProperties.GetName(box) == "Appearance and workspace text").Text = text;
        Click("Review");
        var remember = window.GetVisualDescendants().OfType<CheckBox>().Single(box =>
            box.IsEffectivelyVisible && Equals(box.Content, "Remember for future administrator launches"));
        Assert.True(remember.IsChecked);
        Assert.Contains(window.GetVisualDescendants().OfType<Button>(),
            button => button.IsEffectivelyVisible && Equals(button.Content, "Apply and remember"));
        if (sessionOnly) remember.IsChecked = false;
        Click(sessionOnly ? "Apply for this session" : "Apply and remember");
        await settings.WaitAsync(TimeSpan.FromSeconds(10));

        void Click(string label)
        {
            Dispatcher.UIThread.RunJobs();
            window.GetVisualDescendants().OfType<Button>().Last(button => button.IsEffectivelyVisible && Equals(button.Content, label))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }
    }
}
