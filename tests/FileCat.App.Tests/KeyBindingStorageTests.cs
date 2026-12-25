using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Commands;
using FileCat.Core.Localization;
using FileCat.Core.State;
using FileCat.Tests;

namespace FileCat.App.Tests;

/// <summary>
/// Row T-31 of <c>CONVERSION_RULES.md</c> §5: a shortcut is stored in one form in every language and shown by the names
/// that the keys have for people. The other names here are those of a German keyboard.
/// </summary>
public sealed class KeyBindingStorageTests
{
    private static readonly UiLanguage OtherNames = WithKeyNames(new("Ctrl", "Strg"), new("Shift", "Umschalt"), new("Delete", "Entf"), new("PageDown", "Bild ab"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [AvaloniaTheory]
    [InlineData(false, "Ctrl+Shift+Del")]
    [InlineData(true, "Strg+Umschalt+Entf")]
    public async Task Captured_binding_is_saved_in_invariant_form(bool otherNames, string shown)
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        using var language = Loc.UseForTest(otherNames ? OtherNames : LanguageRegistry.English);
        try
        {
            var changing = vm.ChangeShortcutAsync(CommandIds.Duplicate);
            Border? Capture() => window.GetVisualDescendants().OfType<Border>().FirstOrDefault(border => AutomationProperties.GetName(border) == "New shortcut");
            for (int i = 0; i < 250 && Capture() is not { IsFocused: true }; i++) await Task.Delay(20, Ct);
            window.KeyPress(Key.Delete, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.Delete, null);
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(shown, Capture()!.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text));
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await changing.WaitAsync(TimeSpan.FromSeconds(10), Ct);

            Assert.Equal(["Ctrl+Shift+Delete"], services.Settings.KeyBindings[CommandIds.Duplicate]);
            Assert.Contains(shown, vm.RecentNotifications[^1].Message, StringComparison.Ordinal);
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [Fact]
    public void Displayed_through_KeyNames()
    {
        var bindings = new Dictionary<string, string[]> { [CommandIds.Duplicate] = ["Ctrl+Shift+Delete", "Ctrl+Comma"], [CommandIds.Settings] = [] };
        var registry = CommandRegistry.CreateDefault();
        using (Loc.UseForTest("en"))
        {
            Assert.Equal("Ctrl+Shift+Del", new Keymap(registry, bindings).GetGestureText(CommandIds.Duplicate));
            Assert.Equal([$"{CommandIds.Duplicate} = Ctrl+Shift+Del, Ctrl+,", $"{CommandIds.Settings} = "], Lines(bindings));
        }
        using (Loc.UseForTest(OtherNames))
        {
            Assert.Equal("Strg+Umschalt+Entf", new Keymap(registry, bindings).GetGestureText(CommandIds.Duplicate));
            Assert.Equal([$"{CommandIds.Duplicate} = Strg+Umschalt+Entf, Strg+,", $"{CommandIds.Settings} = "], Lines(bindings));
        }

        static string[] Lines(IReadOnlyDictionary<string, string[]> bindings) => SettingsDialog.BindingLines(bindings).ReplaceLineEndings("\n").Split('\n');
    }

    public static TheoryData<bool, string, string> Typed() => new()
    {
        // The invariant form and the aliases that a settings file may have, whatever the language.
        { false, "Ctrl+Shift+Delete", "Ctrl+Shift+Delete" },
        { false, "Control+Shift+Del", "Ctrl+Shift+Delete" },
        { false, "ctrl+alt+pgdn", "Ctrl+Alt+PageDown" },
        { false, "Ctrl+Comma", "Ctrl+Comma" },
        { true, "Ctrl+Shift+Delete", "Ctrl+Shift+Delete" },
        { true, "Ctrl+Alt+PgDn", "Ctrl+Alt+PageDown" },
        // The names that the box itself shows.
        { false, "Ctrl+Shift+Del", "Ctrl+Shift+Delete" },
        { false, "Ctrl+,", "Ctrl+Comma" },
        { false, "Alt+F7, Ctrl+,", "Alt+F7|Ctrl+Comma" },
        { true, "Strg+Umschalt+Entf", "Ctrl+Shift+Delete" },
        { true, "strg+alt+bild ab, Strg+,", "Ctrl+Alt+PageDown|Ctrl+Comma" },
    };

    [Theory]
    [MemberData(nameof(Typed))]
    public void Settings_text_box_accepts_both_forms(bool otherNames, string typed, string stored)
    {
        using var language = Loc.UseForTest(otherNames ? OtherNames : LanguageRegistry.English);

        var bindings = SettingsDialog.ParseBindings($"# comment\n{CommandIds.Duplicate} = {typed}\n", CommandRegistry.CreateDefault(), out LocalizedText? error);

        Assert.Null(error);
        Assert.Equal(stored.Split('|'), Assert.Single(bindings).Value);
    }

    [Fact]
    public void Settings_text_box_refuses_what_is_no_shortcut()
    {
        using var language = Loc.UseForTest(OtherNames);
        SettingsDialog.ParseBindings($"{CommandIds.Duplicate} = Strg+", CommandRegistry.CreateDefault(), out LocalizedText? error);
        Assert.Contains("“Strg+”", error, StringComparison.Ordinal);
    }

    /// <summary>Whatever the box shows, OK stores the same shortcuts in the form that has no language.</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Settings_text_box_saves_the_invariant_form(bool otherNames)
    {
        using var authority = ProcessAuthorityScopes.Ordinary();
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        using var language = Loc.UseForTest(otherNames ? OtherNames : LanguageRegistry.English);
        try
        {
            services.Settings.KeyBindings = new() { [CommandIds.Duplicate] = ["Ctrl+Shift+Del", "Ctrl+,"], [CommandIds.Checksum] = ["Alt+PgDn"] };
            var showing = vm.ShowSettingsAsync(SettingsPage.Keyboard);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var box = window.GetVisualDescendants().OfType<TextBox>().Single(box => AutomationProperties.GetName(box) == "Custom bindings");
            Assert.Equal($"{CommandIds.Duplicate} = {(otherNames ? "Strg+Umschalt+Entf, Strg+," : "Ctrl+Shift+Del, Ctrl+,")}\n" +
                $"{CommandIds.Checksum} = {(otherNames ? "Alt+Bild ab" : "Alt+PgDn")}", box.Text!.ReplaceLineEndings("\n"));
            window.GetVisualDescendants().OfType<Button>().Single(button => button.IsDefault &&
                    button.GetVisualAncestors().OfType<Border>().Any(border => border.Classes.Contains("dialogFooter")))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await showing.WaitAsync(TimeSpan.FromSeconds(10), Ct);

            Assert.Equal(["Ctrl+Shift+Delete", "Ctrl+Comma"], services.Settings.KeyBindings[CommandIds.Duplicate]);
            Assert.Equal(["Alt+PageDown"], services.Settings.KeyBindings[CommandIds.Checksum]);
            var saved = JsonNode.Parse(File.ReadAllText(services.Paths.SettingsFile))!["KeyBindings"]!;
            Assert.Equal("[\"Ctrl+Shift+Delete\",\"Ctrl+Comma\"]", saved[CommandIds.Duplicate]!.ToJsonString().Replace("\\u002B", "+", StringComparison.Ordinal));
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    /// <summary>The fixture was written by FileCat 1.2.0, which stored the names that it showed ("PgDn").</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Saved_file_from_the_baseline_loads(bool otherNames)
    {
        string root = Path.Combine(Path.GetTempPath(), "filecat-app-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var paths = AppPaths.Resolve(overrideRoot: root);
            Directory.CreateDirectory(paths.SettingsDirectory);
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Baseline", "settings-keybindings.json"), paths.SettingsFile);
            using var language = Loc.UseForTest(otherNames ? OtherNames : LanguageRegistry.English);
            using var services = AppServices.CreateForPaths(paths);

            Assert.Equal(["Ctrl+Alt+PgDn"], services.Settings.KeyBindings[CommandIds.Settings]);
            Assert.Empty(services.Keymap.Conflicts);
            Assert.Equal(CommandIds.Settings, services.Keymap.Resolve(new KeyChord("PageDown", KeyMods.Ctrl | KeyMods.Alt), CommandContext.Panel));
            Assert.Equal(otherNames ? "Strg+Alt+Bild ab" : "Ctrl+Alt+PgDn", services.Keymap.GetGestureText(CommandIds.Settings));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { }
        }
    }

    [Theory]
    [InlineData(false, "Ctrl+Shift+Del")]
    [InlineData(true, "Strg+Umschalt+Entf")]
    public void Binding_conflict_message_shows_the_key_name_not_the_stored_form(bool otherNames, string shown)
    {
        using var language = Loc.UseForTest(otherNames ? OtherNames : LanguageRegistry.English);
        var registry = CommandRegistry.CreateDefault();
        Assert.Equal(registry.Get(CommandIds.Duplicate)!.Context, registry.Get(CommandIds.Checksum)!.Context);

        string conflict = Assert.Single(new Keymap(registry, new Dictionary<string, string[]>
        {
            [CommandIds.Duplicate] = ["Ctrl+Shift+Delete"], [CommandIds.Checksum] = ["Ctrl+Shift+Delete"],
        }).Conflicts);

        Assert.Contains(shown, conflict, StringComparison.Ordinal);
        Assert.DoesNotContain("Ctrl+Shift+Delete", conflict, StringComparison.Ordinal);
    }

    /// <summary>English in which some keys have other names.</summary>
    private static UiLanguage WithKeyNames(params KeyNameEntry[] names)
    {
        using var stream = typeof(Loc).Assembly.GetManifestResourceStream(RegistryFormat.ResourceName)!;
        byte[] registry = new byte[stream.Length];
        stream.ReadExactly(registry);
        return new UiLanguage(RegistryFormat.Read(registry, out _)!.Single(entry => entry.Id == LanguageRegistry.English.Id) with { KeyNames = names });
    }
}
