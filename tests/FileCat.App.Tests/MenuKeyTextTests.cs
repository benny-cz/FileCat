using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Commands;
using FileCat.Core.Localization;
using Xunit;

namespace FileCat.App.Tests;

/// <summary>A menu names a key as the rest of FileCat does, not as Avalonia does (docs/design/localization/UI_AND_PLATFORMS.md §3.3).</summary>
public sealed class MenuKeyTextTests
{
    /// <summary>The German names of lang/keynames.json for the keys of these tests, so that an English one is noticed.</summary>
    private static readonly UiLanguage German = new(new RegistryEntry
    {
        Id = "de", Name = "German", Endonym = "Deutsch", Script = "Latn", State = LanguageState.Preview, Enabled = true, Match = ["de"], Windows = "de",
        KeyNames =
        [
            new KeyNameEntry("Ctrl", "Strg") { Spoken = "Steuerung" }, new KeyNameEntry("Shift", "Umschalt"),
            new KeyNameEntry("Enter", "Eingabe") { Spoken = "Eingabetaste" }, new KeyNameEntry("Delete", "Entf") { Spoken = "Entfernen" },
        ],
    });

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Every_menu_item_with_a_bound_command_shows_the_key_name_of_its_first_chord(bool isGerman)
    {
        using var language = isGerman ? Loc.UseForTest(German) : null;
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var bar = ItemsOf(window.MainMenu).ToList();
            var ofFile = ItemsOf(ContextMenuFactory.Build(vm)).ToList();
            var ofFolder = ItemsOf(ContextMenuFactory.BuildBackground(vm, vm.Workspace.ActivePanel!, vm.ActiveTab!, vm.ActiveTab!.Location!)).ToList();
            int Checked(IEnumerable<MenuItem> items)
            {
                int bound = 0;
                foreach (var item in items)
                {
                    var chord = CommandOf(services, item) is { } id ? services.Keymap.GetChords(id).FirstOrDefault() : default;
                    Assert.Equal(chord.Key is null ? null : KeyNames.Display(chord), MenuKeyText.GetText(item));
                    if (chord.Key is not null) bound++;
                }
                return bound;
            }
            Assert.InRange(Checked(bar), 60, bar.Count);
            Assert.InRange(Checked(ofFile), 5, ofFile.Count);
            Assert.InRange(Checked(ofFolder), 3, ofFolder.Count);

            // The theme draws it. Avalonia would write "Alt+Return" here, in every language.
            var file = window.MainMenu.Items.OfType<MenuItem>().First();
            file.IsSubMenuOpen = true;
            Dispatcher.UIThread.RunJobs();
            var properties = ItemsOf(window.MainMenu).Single(item => Equals(item.Tag, CommandIds.Properties));
            properties.IsSubMenuOpen = false;
            Assert.Equal(isGerman ? "Alt+Eingabe" : "Alt+Enter", DrawnKey(properties));
            file.IsSubMenuOpen = false;
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    /// <summary>The menu of a tab shows the keys that the person has bound, and only where they act on that tab.</summary>
    [AvaloniaFact]
    public void The_menu_of_a_tab_shows_the_keys_that_act_on_it()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var panel = vm.Workspace.ActivePanel!;
            var before = panel.ActiveTab!;
            var active = panel.OpenTab(before.Location!);
            Assert.Same(active, panel.ActiveTab);
            var view = window.GetVisualDescendants().OfType<PanelView>().First(v => ReferenceEquals(v.DataContext, panel));
            string Keys(TabViewModel tab) => string.Join(", ", view.BuildTabMenu(panel, tab).Items.OfType<MenuItem>()
                .Where(item => item.Header is "Close tab" or "Move tab left" or "Move tab right").Select(item => MenuKeyText.GetText(item) ?? "none"));
            Assert.Equal("Ctrl+W, Ctrl+Shift+PgUp, Ctrl+Shift+PgDn", Keys(active));
            Assert.Equal("none, none, none", Keys(before));

            services.Settings.KeyBindings[CommandIds.CloseTab] = ["Alt+Q"];
            services.Settings.KeyBindings[CommandIds.MoveTabLeft] = [];
            vm.ApplySettings();
            Assert.Equal("Alt+Q, none, Ctrl+Shift+PgDn", Keys(active));
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    /// <summary>A screen reader hears the words for the keys, and nothing after the shortcut is gone.</summary>
    [AvaloniaFact]
    public void Accelerator_key_is_exposed_to_automation()
    {
        using var language = Loc.UseForTest(German);
        var item = new MenuItem();
        var peer = ControlAutomationPeer.CreatePeerForElement(item);
        Assert.True(string.IsNullOrEmpty(peer.GetAcceleratorKey()));

        MenuKeyText.SetChord(item, KeyChord.Parse("Ctrl+Shift+Delete"));
        Assert.Equal("Strg+Umschalt+Entf", MenuKeyText.GetText(item));
        Assert.Equal(KeyNames.Display(KeyChord.Parse("Ctrl+Shift+Delete"), KeyNameUse.Spoken), peer.GetAcceleratorKey());
        Assert.Contains("Entfernen", peer.GetAcceleratorKey(), StringComparison.Ordinal);

        foreach (KeyChord? none in new KeyChord?[] { null, default(KeyChord) })
        {
            MenuKeyText.SetChord(item, KeyChord.Parse("F5"));
            MenuKeyText.SetChord(item, none);
            Assert.Null(MenuKeyText.GetText(item));
            Assert.True(string.IsNullOrEmpty(peer.GetAcceleratorKey()));
        }
    }

    /// <summary>An item with a gesture would show Avalonia's name of the key where another theme draws it.</summary>
    [AvaloniaFact]
    public void No_menu_item_sets_InputGesture()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            Assert.DoesNotContain(ItemsOf(window.MainMenu).Concat(ItemsOf(ContextMenuFactory.Build(vm))), item => item.InputGesture is not null);
        }
        finally { AccessibilityTests.Close(services, window, root); }

        string code = Path.Combine(RepositoryRoot(), "src", "FileCat.App");
        var files = Directory.EnumerateFiles(code, "*.*", SearchOption.AllDirectories)
            .Where(file => Path.GetExtension(file) is ".cs" or ".axaml" && !file.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"));
        Assert.DoesNotContain(files, file => File.ReadLines(file).Any(line => line.Contains("InputGesture =", StringComparison.Ordinal) || line.Contains("InputGesture=", StringComparison.Ordinal)));
    }

    /// <summary>Avalonia builds the menu of a text box itself, with gestures. FileCat's theme does not draw those, so they become chords.</summary>
    [AvaloniaFact]
    public void The_menu_of_a_text_box_shows_its_keys_by_the_same_names()
    {
        using var language = Loc.UseForTest(German);
        var menu = Assert.IsType<MenuFlyout>(Avalonia.Application.Current!.FindResource("DefaultTextBoxContextFlyout"));
        Assert.Equal(3, menu.Items.Count);
        Assert.All(menu.Items.OfType<MenuItem>(), item => Assert.NotNull(item.InputGesture));

        var own = new MenuItem { InputGesture = TextBox.CopyGesture };
        Assert.Equal(KeyMapper.ToChord(Key.C, TextBox.CopyGesture!.KeyModifiers), MenuKeyText.GetChord(own));
        Assert.Equal(KeyNames.Display(MenuKeyText.GetChord(own)!.Value), MenuKeyText.GetText(own));
        own.InputGesture = null;
        Assert.Null(MenuKeyText.GetText(own));
    }

    private static IEnumerable<MenuItem> ItemsOf(ItemsControl menu) =>
        menu.Items.OfType<MenuItem>().SelectMany(item => new[] { item }.Concat(ItemsOf(item)));

    /// <summary>The command that an item runs: the main menu keeps it in the tag, the context menus show its title.</summary>
    private static string? CommandOf(AppServices services, MenuItem item) =>
        item.Tag is string tag && services.Commands.Get(tag) is not null ? tag
        : services.Commands.All.FirstOrDefault(command => ContextMenuFactory.HeaderOf(command.ShownTitle).Equals(item.Header))?.Id;

    private static string? DrawnKey(MenuItem item) =>
        item.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "PART_InputGestureText").Text;

    private static string RepositoryRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "FileCat.slnx"))) folder = folder.Parent ?? throw new InvalidOperationException("The tests run outside the repository.");
        return folder.FullName;
    }
}
