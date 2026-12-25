using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Tests;

namespace FileCat.Core.Tests;

/// <summary>
/// The texts of the commands: which ones a command has, and that English says what it said before they became messages.
/// <c>Baseline/command-texts.tsv</c> was written on each system by the code before that change.
/// </summary>
public sealed class CommandTextTests
{
    private static readonly BaselineFile s_baseline = new("FileCat.Core.Tests", "command-texts.tsv");
    private static readonly (string Name, HostSystem System, BinKind Bin)[] s_systems =
        [("windows", HostSystem.Windows, BinKind.RecycleBin), ("macos", HostSystem.MacOS, BinKind.MacTrash), ("linux", HostSystem.Linux, BinKind.Trash)];

    /// <summary>A command's ID with its title, key-bar label, description and search words.</summary>
    private sealed record Texts(string Id, string? Title, string? KeyBar, string? Description, string? Keywords)
    {
        public static Texts Of(CommandDefinition command) => new(command.Id, command.Title, command.KeyBarLabel, command.Description, command.Keywords);

        public static Texts Of(string[] cells) => new(cells[0], cells[2], Absent(cells[3]), Absent(cells[4]), Absent(cells[5]));

        private static string? Absent(string? text) => text is "" ? null : text;
    }

    /// <summary>The commands that the baseline knows: the one for the language came with the languages.</summary>
    private static CommandRegistry Known() => CommandRegistry.CreateDefault(hasLanguageChoice: false);

    private static Texts[] Shown() => [.. Known().All.Select(Texts.Of)];

    private static Texts[] Before(string? system = null) => [.. s_baseline.Read().Where(cells => cells[1] == (system ?? BaselineFile.ThisSystem)).Select(Texts.Of)];

    [Fact]
    public void Every_command_has_a_title() => Assert.DoesNotContain(CommandRegistry.CreateDefault().All, command => string.IsNullOrWhiteSpace(command.Title));

    [Fact]
    public void Language_command_is_there_when_there_is_a_choice_and_has_its_texts()
    {
        var command = Assert.Single(CommandRegistry.CreateDefault(hasLanguageChoice: true).All, command => Known().Get(command.Id) is null);
        Assert.Equal(new Texts(CommandIds.Language, "Language…", null, "Choose the language of FileCat's interface.", "locale;translation;interface language"), Texts.Of(command));
        Assert.Equal(CommandCategory.Application, command.Category);
        Assert.Empty(command.DefaultGestures);
    }

    [Fact]
    public void No_text_is_empty()
    {
        foreach (var command in Shown())
        {
            Assert.NotEqual("", command.KeyBar);
            Assert.NotEqual("", command.Description);
            Assert.DoesNotContain(command.Keywords?.Split(';') ?? [], word => word.Length == 0 || word != word.Trim());
        }
    }

    [Fact]
    public void Key_bar_label_description_and_keywords_exist_exactly_where_the_baseline_has_them()
    {
        static string[] Present(IEnumerable<Texts> commands) =>
        [
            .. commands.OrderBy(command => command.Id, StringComparer.Ordinal).Select(command =>
                $"{command.Id}: {(command.KeyBar is null ? "-" : "key bar")}, {(command.Description is null ? "-" : "description")}, {(command.Keywords is null ? "-" : "keywords")}"),
        ];

        Assert.Equal(Present(Before()), Present(Shown()));
    }

    [Fact]
    public void English_texts_equal_the_baseline()
    {
        if (BaselineFile.IsWritten)
        {
            s_baseline.Write(Shown().Select(command =>
                new[] { command.Id, BaselineFile.ThisSystem, command.Title, command.KeyBar, command.Description, command.Keywords }), systemColumn: 1);
            return;
        }

        var before = Before().ToDictionary(command => command.Id, StringComparer.Ordinal);
        var shown = Shown();
        Assert.Equal(before.Keys.Order(StringComparer.Ordinal), shown.Select(command => command.Id).Order(StringComparer.Ordinal));
        foreach (var command in shown) Assert.Equal(before[command.Id], command);
    }

    /// <summary>The registry holds the title of the system that it runs on, so the titles of all three are asked for here.</summary>
    [Fact]
    public void Titles_that_differ_by_system_select_by_HostSystem()
    {
        (string Message, string Id, Func<HostSystem, string> Title)[] titles =
            [(nameof(CommandTitlesMsg.HiddenData), CommandIds.HiddenData, CommandTitlesMsg.HiddenData), (nameof(CommandTitlesMsg.Reveal), CommandIds.Reveal, CommandTitlesMsg.Reveal)];
        Assert.Equal(titles.Select(title => title.Message), Selected("CommandTitles"));
        foreach (var (name, system, _) in s_systems)
            foreach (var (_, id, title) in titles)
                Assert.Equal(Before(name).Single(command => command.Id == id).Title, title(system));
    }

    [Fact]
    public void Descriptions_name_the_bin_of_each_system()
    {
        Assert.Equal([nameof(CommandDescriptionsMsg.Delete)], Selected("CommandDescriptions"));
        foreach (var (name, _, bin) in s_systems)
            Assert.Equal(Before(name).Single(command => command.Id == CommandIds.Delete).Description, CommandDescriptionsMsg.Delete(bin));
    }

    /// <summary>The messages of an area that have a text for each member of an enum.</summary>
    private static IEnumerable<string> Selected(string area) =>
        CatalogForTests.All("FileCat.Core").Where(message => message.Area == area && message.VariantKeys.Count > 1).Select(message => message.Name);

    [Fact]
    public void Keywords_split_at_semicolons_in_the_UI_language_and_in_English()
    {
        var before = Before().ToDictionary(command => command.Id, command => command.Keywords?.Split(';') ?? [], StringComparer.Ordinal);
        using var language = Loc.UseForTest("qps-ploc");
        foreach (var command in Known().All)
        {
            var (english, shown) = (command.EnglishKeywords, Loc.Keywords(command.Keywords));
            Assert.Equal(before[command.Id], english);
            Assert.Equal(english.Count, shown.Count);
            // The test language changes every word that has a letter.
            Assert.DoesNotContain(english.Zip(shown), pair => pair.First == pair.Second && pair.First.Any(char.IsAsciiLetter));
        }
        Assert.Empty(Loc.Keywords(null));
        Assert.Equal(["one word", "two"], Loc.Keywords(LocalizedText.Rendered(" one word ;two;")));
    }

    /// <summary>A command holds its messages, so its records are English while its window is not.</summary>
    [Fact]
    public void A_command_has_its_English_title_in_every_language()
    {
        var before = Before().ToDictionary(command => command.Id, StringComparer.Ordinal);
        using var language = Loc.UseForTest("qps-ploc");
        foreach (var command in Known().All)
        {
            Assert.Equal(before[command.Id].Title, command.EnglishTitle);
            Assert.StartsWith("[", command.ShownTitle, StringComparison.Ordinal);
        }
    }
}
