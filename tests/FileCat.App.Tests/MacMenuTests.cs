using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using FileCat.Core.Commands;
using FileCat.Core.Localization;

namespace FileCat.App.Tests;

/// <summary>FileCat's own items of the application menu of macOS. They are made on every system here; what macOS shows is a gate of its own (G-EX7-MAC).</summary>
public sealed class MacMenuTests
{
    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("qps-ploc")]
    public void About_and_Settings_items_are_the_command_titles(string language)
    {
        using var scope = Loc.UseForTest(language);
        using var fixture = new LanguageFixture();
        string[] shown = [.. Items(App.BuildMacMenu(fixture.Vm)).Select(item => item.Header!)];
        Assert.Equal(new[] { CommandIds.About, CommandIds.Settings }.Select(id => AccessKeys.Strip(fixture.Services.Commands.Get(id)!.ShownTitle)), shown);
        Assert.All(shown, text => Assert.DoesNotContain('_', text));
        if (language == "en") Assert.Equal(["About FileCat", "Settings…"], shown);
        else Assert.All(shown, text => Assert.True(text[0] == '[' && text[^1] == ']', text));
    }

    [AvaloniaFact]
    public async Task Click_runs_the_command()
    {
        using var fixture = new LanguageFixture();
        foreach (var (item, title) in Items(App.BuildMacMenu(fixture.Vm)).Zip(["About FileCat", "Settings"]))
        {
            Assert.Empty(fixture.Cards);
            ((INativeMenuItemExporterEventsImplBridge)item).RaiseClicked();
            await fixture.Until(() => fixture.Cards.Count == 1);
            Assert.StartsWith(title + "\n", LanguageFixture.TextOf(fixture.Cards[0]), StringComparison.Ordinal);
            fixture.Cards[0].CloseButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await fixture.Until(() => fixture.Cards.Count == 0);
        }
    }

    [AvaloniaFact]
    public void Items_have_no_gesture()
    {
        using var fixture = new LanguageFixture();
        var items = App.BuildMacMenu(fixture.Vm).Items;
        Assert.Equal(2, items.Count);
        Assert.All(items, item => Assert.Null(Assert.IsType<NativeMenuItem>(item).Gesture)); // The key map handles the keys.
    }

    /// <summary>Avalonia has added its own items by the time FileCat's window exists.</summary>
    [AvaloniaFact]
    public void Items_stand_before_those_that_Avalonia_has_added()
    {
        using var fixture = new LanguageFixture();
        var line = new NativeMenuItemSeparator();
        var quit = new NativeMenuItem("Quit");
        var menu = new NativeMenu { line, quit };
        App.AddToMacMenu(menu, fixture.Vm);
        Assert.Equal(["About FileCat", "Settings…"], menu.Items.Take(2).Cast<NativeMenuItem>().Select(item => item.Header));
        Assert.Equal([line, quit], menu.Items.Skip(2));
        Assert.All(menu.Items, item => Assert.Same(menu, item.Parent));
    }

    private static IEnumerable<NativeMenuItem> Items(NativeMenu menu) => menu.Items.Cast<NativeMenuItem>();
}
