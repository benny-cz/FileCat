using System.Text.Json;
using FileCat.Core.Commands;
using FileCat.Core.Localization;
using FileCat.Tests;

namespace FileCat.Terminal.Tests;

/// <summary>
/// Letter commands under keyboard layouts of other scripts (<c>UI_AND_PLATFORMS.md</c> §5.4). The key of a command types another
/// letter there; its twin is the Latin letter of the same key.
/// </summary>
public sealed class LayoutTwinTests
{
    private const string VisibleFile = "one.txt";

    /// <summary>The tables of the fixture's language list, which are those of the specification, and of the product's own list.</summary>
    private static readonly (string Id, (char Typed, char Latin)[] Twins)[] Tables =
        [.. Read("tests/FileCat.Localization.Tests/Fixtures/repository/lang/languages.json"), .. Read("lang/languages.json")];

    [Theory]
    [InlineData("ru")]
    [InlineData("uk")]
    [InlineData("he")]
    public void Twin_triggers_its_command_on_a_page_of_letter_commands(string id)
    {
        using var languages = LanguageRegistry.UseForTest([LanguageRegistry.English, Language(id)]);
        var twins = Tables.First(t => t.Id == id).Twins;
        Assert.InRange(twins.Length, 24, 26);
        foreach (var (typed, latin) in twins)
        {
            Assert.Equal(latin, TerminalInput.LayoutTwin(typed));
            if (char.IsLower(typed)) Assert.Equal(char.ToUpperInvariant(latin), TerminalInput.LayoutTwin(char.ToUpperInvariant(typed)));
        }

        // On the panels: C lists the actions, S finds a name, O sorts, and others. Q and W of the Hebrew layout type no letters.
        string[] opened = [.. "csfhmotwy".Select(latin => (Latin: latin, Typed: twins.FirstOrDefault(t => t.Latin == latin).Typed)).Where(t => t.Typed != 0).Select(t =>
        {
            string expected = StackAfter(t.Latin);
            Assert.NotEqual("Panels", expected);
            Assert.Equal(expected, StackAfter(t.Typed));
            if (char.IsLower(t.Typed)) Assert.Equal(expected, StackAfter(char.ToUpperInvariant(t.Typed)));
            return expected;
        })];
        Assert.Equal(["Panels > Actions", "PanelFind"], opened[..2]);
        Assert.Equal(id == "he" ? 8 : 9, opened.Distinct().Count());
    }

    [Fact]
    public void Twin_in_a_text_field_on_key_capture_or_in_vi_keys_is_text()
    {
        using var languages = LanguageRegistry.UseForTest([LanguageRegistry.English, Language("ru")]);
        using (var harness = Start())
        {
            // Find a name, where s would be typed as well.
            harness.Type("s");
            Assert.Equal("PanelFind", harness.Stack);
            harness.Type("Рыс");
            Assert.Contains("Рыс", harness.Frame(), StringComparison.Ordinal);
            Assert.Equal("PanelFind", harness.Stack);
            harness.Key("Escape");

            harness.Key("F1");
            harness.Key("K");
            Assert.EndsWith("KeyCapture", harness.Stack, StringComparison.Ordinal);
            harness.Type("ы");
            Assert.Contains("ы", harness.Frame(), StringComparison.Ordinal);
            Assert.EndsWith("KeyCapture", harness.Stack, StringComparison.Ordinal);
        }

        // Vi's h, j, k, l, g, G, n, N and H: no movement and not what the letters do without vi keys. S is no key of vi.
        using (var harness = Start("{ \"navigation\": \"vi\" }"))
        {
            foreach (char typed in "ролдпПтТР")
            {
                harness.Type(typed.ToString());
                Assert.Equal(("Panels", VisibleFile, ""), (harness.Stack, harness.Session.FocusedNameForTests, harness.Session.StatusForTests));
            }
            harness.Type("ы");
            Assert.Equal("PanelFind", harness.Stack);
        }

        // A movement that the key file puts on the letter O keeps its key from opening the page of sort orders.
        using (var harness = Start("{ \"move.down\": [\"O\"] }"))
        {
            harness.Type("щ");
            Assert.Equal("Panels", harness.Stack);
            harness.Type("ы");
            Assert.Equal("PanelFind", harness.Stack);
        }
    }

    /// <summary>In vi mode k answers no question, and neither does its key under a Russian layout; the letters of the other answers do.</summary>
    [Fact]
    public void Vi_keys_answer_no_question_under_another_layout_either()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var languages = LanguageRegistry.UseForTest([LanguageRegistry.English, Language("ru")]);
        using var fixture = new TerminalSessionFixture("twin-decision");
        File.WriteAllText(Path.Join(fixture.Root, TerminalKeyOverrides.FileName), "{ \"navigation\": \"vi\" }");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "source");
        File.WriteAllText(Path.Join(fixture.Destination, "a.txt"), "target");
        fixture.Start();
        Assert.True(fixture.WaitListed("a.txt"), fixture.Frame());
        fixture.Type("G");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F8");
        fixture.Key("F12");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Waiting for your decision", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        fixture.Type("ло");
        Assert.Equal("Panels > Operations > Decision", fixture.Stack);
        Assert.Single(Directory.EnumerateFiles(fixture.Destination));
        fixture.Type("ы"); // S skips.
        Assert.True(fixture.WaitIdle(() => true), fixture.Frame());
        Assert.Equal("target", File.ReadAllText(Path.Join(fixture.Destination, "a.txt")));
        Assert.Single(Directory.EnumerateFiles(fixture.Destination));
    }

    [Fact]
    public void UI_language_table_is_tried_first()
    {
        UiLanguage first = Make("aa", [('ы', 's'), ('ж', 'a')]), second = Make("bb", [('ы', 'x'), ('э', 'b')]),
            off = Make("cc", [('ё', 'c')], isEnabled: false), test = Make("dd", [('ъ', 'd')], LanguageState.Test);
        using var languages = LanguageRegistry.UseForTest([LanguageRegistry.English, first, second, off, test]);

        // English has no table: the others follow in the order of the list. A disabled language and a test language are none of them.
        Assert.Equal(['s', 'a', 'b', null, null], Twins());
        using (Loc.UseForTest(second)) Assert.Equal(['x', 'a', 'b', null, null], Twins());
        using (Loc.UseForTest(first)) Assert.Equal(['s', 'a', 'b', null, null], Twins());
        using (Loc.UseForTest(test)) Assert.Equal(['s', 'a', 'b', null, 'd'], Twins());

        static char?[] Twins() => [.. "ыжэёъ".Select(TerminalInput.LayoutTwin)];
    }

    [Fact]
    public void No_character_has_two_twins_in_one_order()
    {
        Assert.Equal(["ru", "uk", "he"], Tables.Take(3).Select(t => t.Id));
        foreach (var (id, twins) in Tables)
            Assert.True(twins.Length == twins.Select(t => t.Typed).Distinct().Count(), $"{id} has a character twice.");
        // Whichever language comes first, a key is the same command.
        Assert.All(Tables.SelectMany(t => t.Twins).GroupBy(t => t.Typed), typed => Assert.Single(typed.Select(t => t.Latin).Distinct()));
    }

    [Fact]
    public void Twins_are_letters_only()
    {
        Assert.All(Tables.SelectMany(t => t.Twins), twin =>
        {
            Assert.True(char.IsLetter(twin.Typed) && !char.IsAscii(twin.Typed), $"“{twin.Typed}” is typed.");
            Assert.True(char.IsAsciiLetterLower(twin.Latin), $"“{twin.Latin}” is a twin.");
        });

        // Digits and signs are commands of their own, and Latin letters with marks stand on number keys that differ by layout.
        using var languages = LanguageRegistry.UseForTest([LanguageRegistry.English, .. Tables.Take(3).Select(t => Make(t.Id, t.Twins))]);
        Assert.All("0123456789/'-;,.[]?!~éèçàščřžýáíůäöüßñłś№", c => Assert.Null(TerminalInput.LayoutTwin(c)));
    }

    /// <summary>The open pages after one key on the panels, whose focus is on a file.</summary>
    private static string StackAfter(char typed)
    {
        using var harness = Start();
        harness.Type(typed.ToString());
        return harness.Stack;
    }

    private static TerminalPanelHarness Start(string? keys = null)
    {
        var harness = new TerminalPanelHarness();
        File.WriteAllText(Path.Join(harness.Source, VisibleFile), "one");
        File.WriteAllText(Path.Join(harness.Source, "two.txt"), "two");
        if (keys is not null) File.WriteAllText(Path.Join(harness.Settings, TerminalKeyOverrides.FileName), keys);
        harness.Start();
        harness.Focus(VisibleFile);
        return harness;
    }

    private static UiLanguage Language(string id) => Make(id, Tables.First(t => t.Id == id).Twins);

    /// <summary>A language whose keyboard layout has these twins and, as in a real registry, the capitals of its letters.</summary>
    private static UiLanguage Make(string id, (char Typed, char Latin)[] twins, LanguageState state = LanguageState.Preview, bool isEnabled = true) =>
        new(new RegistryEntry
        {
            Id = id,
            State = state,
            Enabled = isEnabled,
            LayoutTwins = [.. twins, .. twins.Where(t => char.IsLower(t.Typed)).Select(t => (char.ToUpperInvariant(t.Typed), char.ToUpperInvariant(t.Latin)))],
        });

    private static IEnumerable<(string Id, (char Typed, char Latin)[] Twins)> Read(string path)
    {
        using var file = JsonDocument.Parse(File.ReadAllText(Path.Join(CatalogForTests.Root, path)));
        return [.. file.RootElement.GetProperty("languages").EnumerateArray().Where(language => language.TryGetProperty("layoutTwins", out _)).Select(language =>
            (language.GetProperty("id").GetString()!,
             language.GetProperty("layoutTwins").EnumerateObject().Select(twin => (Assert.Single(twin.Name), Assert.Single(twin.Value.GetString()!))).ToArray()))];
    }
}
