using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Commands;
using FileCat.Core.Localization;
using FileCat.Tests;

namespace FileCat.App.Tests;

/// <summary>
/// The command search in a language. <c>Baseline/command-search.tsv</c> was written on each system by the search before it knew
/// a second language: what is typed, then the first five commands that it found.
/// </summary>
public sealed class CommandSearchLanguageTests
{
    private static readonly BaselineFile s_baseline = new("FileCat.App.Tests", "command-search.tsv");

    private static readonly string[] s_typed =
    [
        "copy", "del", "recovry", "new folder", "find files", "open with the system", "ctrl", "f5", "hex", "zip",
        "rename", "sync", "perm", "settings", "theme", "disk", "compare", "attr", "undo", "quit",
    ];

    [Fact]
    public void English_matches_as_the_baseline()
    {
        // The command for the language came with the languages, so the baseline does not have it.
        var registry = CommandRegistry.CreateDefault(hasLanguageChoice: false);
        var keymap = new Keymap(registry, new Dictionary<string, string[]>());
        var entries = registry.All.Select(d => new CommandSearch.Entry(d.Id, d.Title, d.Category.DisplayName(), keymap.GetGestureText(d.Id), MainMenuModel.PathOf(d.Id),
            Loc.Keywords(d.Keywords))).ToList();
        string[] firstWords = [.. registry.All.Select(d => CommandSearchMatcher.Words(d.EnglishTitle).First())];
        string[][] found = [.. firstWords.Concat(s_typed).Distinct().Select(typed =>
            (string[])[BaselineFile.ThisSystem, typed, .. CommandSearch.Rank(typed, entries, [], max: 5).Select(entry => entry.Id)])];
        if (BaselineFile.IsWritten) s_baseline.Write(found, systemColumn: 0);
        else
            Assert.Equal(s_baseline.Read().Where(cells => cells[0] == BaselineFile.ThisSystem).Select(cells => string.Join(' ', cells)).Order(StringComparer.Ordinal),
                found.Select(cells => string.Join(' ', cells)).Order(StringComparer.Ordinal));
    }

    /// <summary>A command as the windows of a language list it.</summary>
    private static CommandSearch.Entry Command(string id, string title, string english, string keywords = "", string englishKeywords = "", string? gesture = null) =>
        new(id, title, "File", gesture, null, Words(keywords), EnglishTitle: english, EnglishKeywords: Words(englishKeywords));

    private static string[] Words(string keywords) => keywords.Split(';', StringSplitOptions.RemoveEmptyEntries);

    private static string[] Ids(string typed, params CommandSearch.Entry[] entries) => [.. CommandSearch.Rank(typed, entries, []).Select(entry => entry.Id)];

    [Theory]
    [InlineData("vytvorit")] // the shown title, without its marks
    [InlineData("SLOŽKU")]
    [InlineData("create fold")] // the English one
    [InlineData("adresář")] // a search word of the language
    [InlineData("mkdir")] // an English one
    [InlineData("vytvorit folder")] // both in one query
    [InlineData("ctrl n")] // what has one form
    public void Translated_and_English_titles_and_keywords_match(string typed)
    {
        using var language = Loc.UseForTest("qps-ploc");
        var command = Command("file.newFolder", "Vytvořit složku…", "Create folder…", "adresář", "mkdir;new folder", "Ctrl+N");
        Assert.Equal(["file.newFolder"], Ids(typed, Command("file.other", "Něco jiného", "Something else"), command));
        Assert.Empty(Ids("kopirovat", command));
    }

    [Theory]
    [InlineData("qps-ploca", "复制文件夹", "文件", true)]
    [InlineData("qps-ploca", "复制文件夹", "夹", true)]
    [InlineData("qps-plocm", "העתקת התיקייה", "תיקייה", true)] // its article is one word with it
    [InlineData("qps-ploc", "Unterordner anlegen", "ordner", false)] // elsewhere a word matches by its beginning
    [InlineData("qps-ploc", "Unterordner anlegen", "unter", true)]
    public void Han_and_Hebrew_words_match_anywhere_in_a_word(string id, string title, string typed, bool isFound)
    {
        using var language = Loc.UseForTest(id);
        Assert.Equal(isFound, Ids(typed, Command("file.x", title, "Something")) is ["file.x"]);
    }

    [Fact]
    public void A_match_in_the_UI_language_comes_before_an_English_only_match_of_the_same_score()
    {
        using var language = Loc.UseForTest("qps-ploc");
        // "Import" is a German title here and another command's English one.
        var own = Command("own", "Import", "Bring in");
        var english = Command("english", "Aaa", "Import");
        Assert.Equal(["own", "english"], Ids("import", english, own));
        Assert.Equal(["own", "english"], Ids("import", own, english));
        // A better match goes before a worse one, whatever its language is.
        Assert.Equal(["english", "own"], Ids("import", Command("own", "Importe ansehen", "Look"), english));
    }

    [Fact]
    public void Equal_results_sort_by_title_in_the_UI_language_collation()
    {
        CommandSearch.Entry[] entries = [Command("z", "Test zebra", "Test 1"), Command("ch", "Test chata", "Test 2"), Command("h", "Test hora", "Test 3"), Command("c", "Test Čeho", "Test 4")];
        using (Loc.UseForTest("en")) Assert.Equal(["c", "ch", "h", "z"], Ids("test", entries));
        // Czech has "ch" after "h".
        using (Loc.UseForTest(LanguageFixture.Make("cs", "Czech", "Čeština", LanguageState.Reviewed))) Assert.Equal(["c", "h", "ch", "z"], Ids("test", entries));
    }

    [Fact]
    public void English_only_match_shows_the_English_title_in_parentheses()
    {
        using var language = Loc.UseForTest(LanguageFixture.Czech);
        var command = Command("file.copy", "Kopírovat", "Copy", "duplikovat", "duplicate");
        string Title(string typed) => Assert.Single(CommandSearch.Rank(typed, [command], [])).Title;

        Assert.Equal("Kopírovat (Copy)", TextDirection.StripIsolates(Title("copy")));
        Assert.Equal("Kopírovat (Copy)", TextDirection.StripIsolates(Title("duplicate")));
        Assert.Equal("Kopírovat (Copy)", TextDirection.StripIsolates(Title("kopir copy"))); // One of the two words is English only.
        Assert.Same(command, Assert.Single(CommandSearch.Rank("kopir", [command], [])));
        Assert.Same(command, Assert.Single(CommandSearch.Rank("file", [command], []))); // The ID and the category have one form.
        Assert.Same(command, Assert.Single(CommandSearch.Rank("", [command], [], allWhenEmpty: true)));
    }

    [Fact]
    public void A_title_that_is_the_same_in_both_languages_stands_alone()
    {
        using var language = Loc.UseForTest("qps-ploc");
        var command = Command("app.ftp", "FTP", "FTP", englishKeywords: "server");
        Assert.Same(command, Assert.Single(CommandSearch.Rank("ftp", [command], [])));
        Assert.Equal("FTP", Assert.Single(CommandSearch.Rank("server", [command], [])).Title); // Not "FTP (FTP)".
    }

    [AvaloniaFact]
    public void The_window_finds_a_command_by_its_title_in_either_language()
    {
        using var fixture = new LanguageFixture(argument: "qps-ploca");
        using var language = Loc.UseForTest("qps-ploca");
        var entries = fixture.Vm.CommandSearchEntries();
        string shown = fixture.Services.Commands.Get(CommandIds.Copy)!.Title;
        Assert.NotEqual("Copy…", shown);
        var own = CommandSearch.Rank(shown, entries, []).First();
        Assert.Equal((CommandIds.Copy, shown), (own.Id, own.Title));
        var english = CommandSearch.Rank("copy", entries, [], int.MaxValue).First(entry => entry.Id == CommandIds.Copy);
        Assert.Contains(shown, english.Title, StringComparison.Ordinal);
        Assert.Contains($"({fixture.Services.Commands.Get(CommandIds.Copy)!.EnglishTitle})", TextDirection.StripIsolates(english.Title), StringComparison.Ordinal);
    }

    /// <summary>The same search in a dialog, where a row is made before anything is typed.</summary>
    [AvaloniaFact]
    public async Task The_palette_shows_the_English_title_of_what_only_English_has_found()
    {
        using var fixture = new LanguageFixture(argument: "qps-ploca");
        using var language = Loc.UseForTest("qps-ploca");
        var command = fixture.Services.Commands.Get(CommandIds.CopyNames)!;
        var palette = fixture.Vm.ShowPaletteAsync();
        await fixture.Until(() => fixture.Cards.Count == 1);
        var card = fixture.Cards[0];
        var filter = card.GetVisualDescendants().OfType<TextBox>().Single();
        var list = card.GetVisualDescendants().OfType<ListBox>().Single();
        string[] Titles() => [.. list.GetVisualDescendants().OfType<ListBoxItem>().Select(row => row.GetVisualDescendants().OfType<TextBlock>().First().Text!)];
        string english = $"({command.EnglishTitle})";

        filter.Text = command.EnglishTitle;
        fixture.Layout();
        Assert.Contains(Titles(), title => title.Contains(command.Title, StringComparison.Ordinal) && TextDirection.StripIsolates(title).Contains(english, StringComparison.Ordinal));
        filter.Text = command.Title;
        fixture.Layout();
        Assert.Contains(command.Title, Titles());
        Assert.DoesNotContain(Titles(), title => title.Contains(english, StringComparison.Ordinal));

        card.CloseButton!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await palette;
    }
}
