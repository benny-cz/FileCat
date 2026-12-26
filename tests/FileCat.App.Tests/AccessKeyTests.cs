using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Core.Commands;
using FileCat.Core.Localization;
using FileCat.Tests;

namespace FileCat.App.Tests;

/// <summary>
/// The letters that reach a menu or a control with Alt (docs/design/localization/UI_AND_PLATFORMS.md §3.1). Rule V-10 compares
/// the keys of every group of every translation when FileCat is built; this is about what Avalonia gets.
/// </summary>
public sealed class AccessKeyTests
{
    /// <summary>The access keys of a window's groups: each level of the menu, Settings and the dialog before a copy.</summary>
    private static async Task<Dictionary<string, List<char>>> Groups()
    {
        var groups = new Dictionary<string, List<char>>();
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var tab = vm.ActiveTab!;
            await SupplementaryReportWindowTests.Until(() => tab.Listing.State == Core.Listing.ListingState.Complete);
            window.UpdateLayout();
            AddLevel("menu", window.MainMenu);

            var settings = SettingsDialog.ShowAsync(vm, SettingsPage.Appearance);
            await AddDialog("settings", settings);
            Assert.True(tab.Listing.FocusName("a.txt"));
            await AddDialog("copy", vm.ExecuteAsync(CommandIds.Copy));
        }
        finally { AccessibilityTests.Close(services, window, root); }
        return groups;

        void AddLevel(string name, ItemsControl level)
        {
            var items = level.Items.OfType<MenuItem>().ToList();
            groups[name] = [.. items.Select(item => AccessKeys.KeyOf(item.Header as string ?? "")).OfType<char>().Select(char.ToUpperInvariant)];
            foreach (var (index, item) in items.Index())
                if (item.Items.Count > 0) AddLevel($"{name}.{index}", item);
        }

        async Task AddDialog(string name, Task dialog)
        {
            await SupplementaryReportWindowTests.Until(() => window.GetVisualDescendants().OfType<DialogCard>().Any());
            window.UpdateLayout();
            var card = window.GetVisualDescendants().OfType<DialogCard>().Last();
            groups[name] = [.. card.GetVisualDescendants().OfType<AccessText>().Where(text => text.IsEffectivelyVisible)
                .Select(text => AccessKeys.KeyOf(text.Text ?? "")).OfType<char>().Select(char.ToUpperInvariant)];
            card.CloseButton!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await SupplementaryReportWindowTests.Until(() => dialog.IsCompleted);
        }
    }

    private static List<char> Duplicates(IEnumerable<char> keys) => [.. keys.GroupBy(key => key).Where(group => group.Count() > 1).Select(group => group.Key)];

    [AvaloniaFact]
    public async Task Pseudo_language_keeps_the_English_access_keys_and_adds_no_duplicate()
    {
        var english = await Groups();
        Assert.InRange(english["menu"].Count, 6, 12);
        using var language = Loc.UseForTest("qps-ploc");
        var pseudo = await Groups();
        Assert.Equal(english.Keys, pseudo.Keys);
        foreach (string group in english.Keys)
        {
            var keys = pseudo[group].Select(Unaccented).ToList();
            Assert.Equal(english[group], keys);
            // A duplicate that English has is left alone (rule V-10).
            Assert.Equal(Duplicates(english[group]), Duplicates(keys));
        }

        // The language puts an accent on every letter, on the marked one too.
        static char Unaccented(char key) => key.ToString().Normalize(NormalizationForm.FormD)[0];
    }

    [AvaloniaFact]
    public async Task Chinese_form_shows_the_Latin_letter_in_parentheses()
    {
        var english = await Groups();
        using var language = Loc.UseForTest("qps-ploca");
        var (services, _, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            string[] headers = [.. window.MainMenu.Items.OfType<MenuItem>().Select(item => item.Header as string ?? "")];
            // macOS has no access keys, so there the letter would mean nothing.
            if (OperatingSystem.IsMacOS()) Assert.All(headers, header => Assert.Null(AccessKeys.KeyOf(header)));
            else
            {
                Assert.All(headers, header => Assert.Matches(@"^［[^_(]+\(_[A-Z]\)］$", header));
                Assert.Equal(english["menu"], headers.Select(header => AccessKeys.KeyOf(header)!.Value));
            }
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    [AvaloniaFact]
    public void Fixture_translation_shows_its_own_distinct_keys()
    {
        var menu = new Menu();
        var window = new Window { Content = menu };
        window.Show();
        try
        {
            string[] english = Fill(null), german = Fill("de"), russian = Fill("ru");
            Assert.Equal(["_File", "_Edit", "E_xit"], english);
            Assert.Equal(["_Datei", "_Bearbeiten", "B_eenden"], german);
            Assert.Equal(["_Файл", "_Правка", "_Выход"], russian);
            foreach (string[] headers in new[] { english, german, russian }) Assert.Empty(Duplicates(headers.Select(header => AccessKeys.KeyOf(header)!.Value)));
        }
        finally { window.Close(); }

        // What the menu's items hold, and that Avalonia has taken the same character for the key.
        string[] Fill(string? id)
        {
            using var language = id is null ? null : Loc.UseForTest(FixtureCatalogs.Language(id));
            menu.ItemsSource = FixtureCatalogs.MenuTexts().Select(text => new MenuItem { Header = text }).ToList();
            window.UpdateLayout();
            var drawn = menu.GetVisualDescendants().OfType<AccessText>().ToList();
            Assert.Equal(3, drawn.Count);
            foreach (var text in drawn) Assert.Equal(AccessKeys.KeyOf(text.Text!)!.Value.ToString(), text.AccessKey, ignoreCase: true);
            return [.. menu.Items.OfType<MenuItem>().Select(item => (string)item.Header!)];
        }
    }

    /// <summary>One message in AXAML, in the menu's model and in a process without access keys.</summary>
    [AvaloniaFact]
    public void Text_with_a_marker_reaches_Avalonia_through_the_formatter_alone()
    {
        using var language = Loc.UseForTest("qps-ploc");
        var (services, _, window, root) = AccessibilityTests.OpenMainWindow();
        try
        {
            var file = window.MainMenu.Items.OfType<MenuItem>().First();
            string header = Assert.IsType<string>(file.Header);
            Assert.Equal('F', AccessKeys.KeyOf(header));
            Assert.Equal(Messages.MainMenuMsg.File, header);
        }
        finally { AccessibilityTests.Close(services, window, root); }
        // Inside another text, and where no window shows it, the mark would be a letter of the text.
        Assert.Null(AccessKeys.KeyOf(Fmt.Parts(Messages.MainMenuMsg.FileText, Messages.MainMenuMsg.MarkText).ToString()));
        using (Loc.UseForTest("qps-ploc", isolation: false)) Assert.Null(AccessKeys.KeyOf(Messages.MainMenuMsg.File));
    }
}
