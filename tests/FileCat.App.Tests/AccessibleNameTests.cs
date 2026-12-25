using System.Text.RegularExpressions;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Commands;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Tests;

namespace FileCat.App.Tests;

/// <summary>
/// What a screen reader is told in the main window, in Settings and in the dialog before a copy
/// (docs/design/localization/UI_AND_PLATFORMS.md §4.1). <c>Invoke-LayoutSweep.ps1 -Check Names</c> asks the same of every
/// other window.
/// </summary>
public sealed class AccessibleNameTests
{
    /// <summary>The pictures of the sweep that <c>Baseline/automation-names.txt</c> lists the names of.</summary>
    private const string Main = "main", Settings = "cmd-app.settings", Copy = "cmd-file.copy";

    /// <summary>The names of a window's controls by the picture that shows it.</summary>
    private static async Task<Dictionary<string, List<string>>> Names()
    {
        var found = new Dictionary<string, List<string>>();
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow(width: 1280, height: 720);
        AccessibleNameFallbackTests.ProductStyles(window);
        try
        {
            var tab = vm.ActiveTab!;
            await SupplementaryReportWindowTests.Until(() => tab.Listing.State == Core.Listing.ListingState.Complete);
            window.UpdateLayout();
            found[Main] = [.. NamesIn(window), .. ItemsOf(window.MainMenu).Select(NameOf).OfType<string>()];
            // A computer with many drives has no room for every place, which then stands in a menu.
            window.Width = 3000;
            window.UpdateLayout();
            found[Main].AddRange(NamesIn(window));

            var settings = SettingsDialog.ShowAsync(vm, SettingsPage.Appearance);
            found[Settings] = await InDialog(window);
            await Dismiss(window, settings);

            Assert.True(tab.Listing.FocusName("a.txt"));
            var copy = vm.ExecuteAsync(CommandIds.Copy);
            found[Copy] = await InDialog(window);
            await Dismiss(window, copy);
        }
        finally { AccessibilityTests.Close(services, window, root); }
        return found;
    }

    private static async Task<List<string>> InDialog(MainWindow window)
    {
        await SupplementaryReportWindowTests.Until(() => Card(window) is not null);
        window.UpdateLayout();
        return [.. NamesIn(Card(window)!)];
    }

    private static DialogCard? Card(MainWindow window) => window.GetVisualDescendants().OfType<DialogCard>().LastOrDefault();

    private static async Task Dismiss(MainWindow window, Task dialog)
    {
        var card = Card(window)!;
        card.CloseButton!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await SupplementaryReportWindowTests.Until(() => dialog.IsCompleted);
    }

    /// <summary>
    /// The names under a control as the sweep lists them. A static text has none of its own: Avalonia reads out what it shows.
    /// The theme names the parts of a scroll bar, in the language of the program's start.
    /// </summary>
    private static IEnumerable<string> NamesIn(Control root) => root.GetVisualDescendants().OfType<Control>().Prepend(root)
        .Where(control => control.IsEffectivelyVisible && control is not TextBlock && control.FindAncestorOfType<ScrollBar>(includeSelf: true) is null).Select(NameOf).OfType<string>();

    private static string? NameOf(Control control)
    {
        if (AutomationProperties.GetName(control) is { Length: > 0 } name) return name;
        return control is TextBox or ComboBox or NumericUpDown or ListBox or Button or Slider or MenuItem or ListBoxItem or TreeViewItem or TabItem or HeaderedContentControl
            && ControlAutomationPeer.CreatePeerForElement(control).GetName() is { Length: > 0 } own ? own : null;
    }

    private static IEnumerable<MenuItem> ItemsOf(ItemsControl menu) =>
        menu.Items.OfType<MenuItem>().SelectMany(item => ItemsOf(item).Prepend(item));

    /// <summary>
    /// A name without the way to the test's folder, which a name says as it is. On macOS a folder on it can end in an underscore
    /// ("/var/folders/g_/…"), which is no marker of FileCat.
    /// </summary>
    private static string WithoutTemporaryFolder(string name)
    {
        string? folder = Path.TrimEndingDirectorySeparator(Path.GetTempPath());
        for (; Path.GetDirectoryName(folder) is { } parent; folder = parent) name = name.Replace(folder!, "", StringComparison.Ordinal);
        return name;
    }

    [AvaloniaFact]
    public async Task Names_hold_no_isolate_and_no_access_key_marker()
    {
        using var language = Loc.UseForTest("qps-plocm");
        foreach (var (picture, names) in await Names())
        {
            Assert.NotEmpty(names);
            Assert.DoesNotContain(names, name => TextDirection.StripIsolates(name) != name);
            Assert.DoesNotContain(names, name => AccessKeys.KeyOf(WithoutTemporaryFolder(name)) is not null);
            Assert.True(names.Count > 5, picture);
        }
    }

    [AvaloniaFact]
    public async Task Every_baseline_name_still_exists()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The names were listed on Windows, whose places have names of their own.");
        string file = Path.Combine(CatalogForTests.Root, "tests", "FileCat.App.Tests", "Baseline", "automation-names.txt");
        var expected = File.ReadLines(file).Select(line => line.Split('\t')).ToLookup(cells => cells[0], cells => cells[1]);
        // The services of a test have no provider for the network (NetworkPlaceTests registers one).
        foreach (var (picture, names) in await Names())
            Assert.Equal((picture, ""), (picture, string.Join(" | ", expected[picture].Except(["Network", .. names]))));
    }

    [AvaloniaFact]
    public async Task Names_are_translated_under_a_pseudo_language()
    {
        using var language = Loc.UseForTest("qps-ploc");
        // What a person, the system or a design has named, and what has no word in it.
        string[] own = [.. ThemeManager.Names, .. Avalonia.Media.FontManager.Current.SystemFonts.Select(font => font.Name),
            .. DriveInfo.GetDrives().Select(drive => drive.Name), "a.txt", "b.txt"];
        foreach (var (picture, names) in await Names())
            Assert.Equal((picture, ""), (picture, string.Join(" | ", names.Where(name => !name.Contains('[') && Regex.IsMatch(name, @"\p{L}{2}") && !own.Contains(name)))));
    }

    /// <summary>What FileCat says of itself, without a control that has the focus.</summary>
    [AvaloniaFact]
    public async Task Announcements_come_from_the_catalog()
    {
        using var language = Loc.UseForTest("qps-ploc");
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            string? tab = null;
            vm.TabAnnounced += text => tab = text;
            await vm.ExecuteAsync(CommandIds.NewTab);
            await vm.ExecuteAsync(CommandIds.NextTab);
            Assert.StartsWith("[", tab, StringComparison.Ordinal);

            vm.Notify(LocalizedText.Rendered("report.txt"));
            Assert.StartsWith("[", vm.NotificationAnnouncement, StringComparison.Ordinal);
            Assert.Contains("report.txt", vm.NotificationAnnouncement, StringComparison.Ordinal);
            string notice = vm.NotificationAnnouncement;
            vm.Notify(LocalizedText.Rendered("report.txt"), true);
            Assert.NotEqual(notice, vm.NotificationAnnouncement);
            Assert.StartsWith("[", vm.NotificationAnnouncement, StringComparison.Ordinal);

            // Every live region of the window says a text of the catalogs or nothing.
            window.UpdateLayout();
            var regions = window.GetVisualDescendants().OfType<Control>().Where(control => AutomationProperties.GetLiveSetting(control) != AutomationLiveSetting.Off).ToList();
            Assert.NotEmpty(regions);
            Assert.All(regions.Select(control => AutomationProperties.GetName(control)).Where(name => !string.IsNullOrEmpty(name)), name => Assert.StartsWith("[", name, StringComparison.Ordinal));
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }
}
