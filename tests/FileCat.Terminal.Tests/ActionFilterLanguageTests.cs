using FileCat.Core.Commands;
using FileCat.Core.Localization;

namespace FileCat.Terminal.Tests;

/// <summary>The filter of filecat-tui's list of actions in a language.</summary>
public sealed class ActionFilterLanguageTests
{
    private sealed record Row(string Shown, string English);

    private static string[] Shown(string typed, params Row[] rows) =>
        [.. TerminalFuzzy.Filter(rows, typed, row => row.Shown, row => row.English, row => row with { Shown = $"{row.Shown} ({row.English})" }).Select(row => row.Shown)];

    [Fact]
    public void Row_matches_by_its_translated_and_by_its_English_title()
    {
        var rows = new[] { new Row("F5 Kopírovat", "F5 Copy"), new Row("F6 Přesunout", "F6 Move"), new Row("F8 Koš", "F8 Trash") };
        Assert.Equal(["F5 Kopírovat"], Shown("kopir", rows));
        Assert.Equal(["F5 Kopírovat (F5 Copy)"], Shown("copy", rows));
        Assert.Equal(["F6 Přesunout"], Shown("f6", rows)); // The key matches in both.
        Assert.Empty(Shown("xyz", rows));
        Assert.Equal(["F5 Kopírovat", "F6 Přesunout", "F8 Koš"], Shown(" ", rows));
    }

    [Fact]
    public void The_better_of_the_two_matches_counts()
    {
        // The first row has the letters scattered in its title and together in its English one.
        var scattered = new Row("Ma ro ve", "Move");
        var row = new Row("Xmove", "Nothing");
        Assert.Equal(["Ma ro ve", "Xmove"], Shown("move", row, scattered));
        Assert.Equal(["Xmove", "Ma ro ve"], Shown("move", row, scattered with { English = "Nothing" }));
    }

    [Theory]
    [InlineData("prilis zlut", "Příliš žluťoučký")]
    [InlineData("ZOLC", "Żółć")]
    [InlineData("обєкт", "об’єкт")]
    [InlineData("夹", "复制文件夹")]
    [InlineData("תיקייה", "העתקת התיקייה")]
    public void Folded_text_is_matched(string typed, string title) => Assert.Equal([title], Shown(typed, new Row(title, "Something")));

    /// <summary>What the filter listed before it folded the texts and knew a second language.</summary>
    [Theory]
    [InlineData("copy", 0, 2)]
    [InlineData("f5", 0, 6)]
    [InlineData("cp", 2, 0, 4, 5)]
    [InlineData("sort", 3, 6)]
    [InlineData("kc", 4, 5)]
    [InlineData("key", 4, 5)]
    [InlineData("ctrl", 1, 2, 6)]
    [InlineData("n", 3, 1)]
    [InlineData("clip", 2)]
    public void English_filter_results_are_as_before(string typed, params int[] listed)
    {
        string[] rows = ["F5 Copy", "Ctrl+L Go to a location", "Ctrl+Shift+C Copy the path to the system clipboard", "Name Sort by name", "KeyCapture", "K Key capture", "Ctrl+F5 Sort the list"];
        Assert.Equal(listed.Select(row => rows[row]), Shown(typed, [.. rows.Select(row => new Row(row, row))]));
    }

    [Theory]
    [InlineData("en", false)]
    [InlineData("qps-ploc", false)] // Without their marks its letters are the English ones.
    [InlineData("qps-ploca", true)]
    public void The_menu_shows_the_English_title_of_what_only_English_has_found(string language, bool isShown)
    {
        using var scope = Loc.UseForTest(language, keyNames: KeyNameUse.Terminal);
        using var harness = new TerminalPanelHarness();
        File.WriteAllText(Path.Join(harness.Source, "one.txt"), "one");
        harness.Start();
        Assert.True(harness.Wait(frame => frame.Contains("one.txt", StringComparison.Ordinal)), harness.Frame());
        harness.Key("G", KeyMods.Ctrl);
        harness.Type("key capture");
        string first = TextDirection.StripIsolates(harness.Session.ActionsForTests[0].Title);
        const string English = "Key capture: what each key sends here";
        Assert.Equal(isShown, first.Contains($"({English})", StringComparison.Ordinal));
        Assert.Equal(language == "en", first == English);
    }
}
