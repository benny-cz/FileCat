using FileCat.Core.Commands;
using FileCat.Core.Localization;
using FileCat.Terminal.Messages;
using FileCat.Tests;

namespace FileCat.Terminal.Tests;

/// <summary>
/// What FileCat's texts show for a key that the terminal, a multiplexer or the desktop keeps for itself. The route is found by
/// the key's part of a text and never by its words, so it is the same in every language
/// (<c>docs/design/localization/UI_AND_PLATFORMS.md</c> §5.2).
/// </summary>
public sealed class TerminalHostRouteTests
{
    /// <summary>A terminal that carries every chord it does not keep for itself, named by the variables it sets.</summary>
    private static TerminalHost Host(params string[] variables) =>
        TerminalHost.Detect(name => variables.Contains(name) ? "1" : null, kittyKeyboard: true, macOS: false);

    private static string Shown(TerminalHost host, string row) => host.Advertise(HintRowTests.Row(row)).ToString();

    [Theory]
    [InlineData("WT_SESSION", "{Alt+Left} Back", "[ Back")]
    [InlineData("WT_SESSION", "{Alt+Left}/{Right} go back and forward", "[ and ] go back and forward")]
    [InlineData("WT_SESSION", "{F1} Help  {F10} Quit", "F1 Help  F10 Quit")]
    [InlineData("GNOME_TERMINAL_SCREEN", "{F1} Help  {F10} Quit", "? Help  Ctrl+Q twice Quit")]
    [InlineData("GNOME_TERMINAL_SCREEN", "{Ctrl+PageUp}/{PageDown} Folders", "Bksp Folders")]
    [InlineData("ZELLIJ", "{Ctrl+T} New tab  {Ctrl+Q} Quit", "the C menu New tab  F10 Quit")]
    // Each key of a row that slashes join gives way for itself, and a way that is there already is not said again.
    [InlineData("GNOME_TERMINAL_SCREEN", "{Enter}/{F10} Quit", "Enter/Ctrl+Q twice Quit")]
    [InlineData("GNOME_TERMINAL_SCREEN", "{F1}/{F3}/{F10} Keys", "?/F3/Ctrl+Q twice Keys")]
    [InlineData("KONSOLE_VERSION", "{Back}/{Ctrl+PageUp} Parent", "Bksp Parent")]
    public void Taken_key_shows_the_key_name_of_its_route(string variable, string row, string shown) => Assert.Equal(shown, Shown(Host(variable), row));

    /// <summary>The same rows in a language whose words are other ones: the keys give way and the words stay.</summary>
    [Fact]
    public void Routes_are_found_by_the_keys_and_not_by_the_words()
    {
        using var scope = Loc.UseForTest("qps-ploc", keyNames: KeyNameUse.Terminal);
        var text = Host("GNOME_TERMINAL_SCREEN").Advertise(HintRowTests.Row("[{F1} Ĥéļṗ F10]  [{F10} Qúíţ]"));
        Assert.Equal($"[? Ĥéļṗ F10]  [{TerminalMsg.CtrlQTwiceText()} Qúíţ]", text.ToString());
    }

    [Fact]
    public void Taken_key_without_a_route_shows_the_menu_message()
    {
        var host = Host("GNOME_TERMINAL_SCREEN");
        var copyPath = HintRowTests.Row("{Ctrl+Shift+C} copies the path");
        Assert.Equal("the C menu copies the path", host.Advertise(copyPath).ToString());
        // With the command line open the menu opens with another key, as the row must say.
        Assert.Equal("the Alt+M menu copies the path", host.Advertise(copyPath, KeyChord.Parse("Alt+M")).ToString());
        Assert.Equal([KeyChord.Parse("Ctrl+Shift+C")], host.TakenChordsIn(copyPath));
        Assert.Empty(host.TakenChordsIn(host.Advertise(copyPath)));
    }

    /// <summary>
    /// The sentences that say how the program ends are other sentences where the terminal keeps F10, Ctrl+Q or both. They read
    /// as the code put them together before there was a catalog, but for the name of Backspace.
    /// </summary>
    [Theory]
    [InlineData(nameof(QuitRoutes.Both), "KONSOLE_VERSION")]
    [InlineData(nameof(QuitRoutes.F10Taken), "GNOME_TERMINAL_SCREEN")]
    [InlineData(nameof(QuitRoutes.CtrlQTaken), "ZELLIJ")]
    [InlineData(nameof(QuitRoutes.BothTaken), "GNOME_TERMINAL_SCREEN", "ZELLIJ")]
    public void Quit_sentences_select_by_QuitRoutes(string routes, params string[] variables)
    {
        var host = Host(variables);
        Assert.Equal(routes, host.QuitRoutes.ToString());
        KeyChord help = KeyChord.Parse("F1"), menu = KeyChord.Parse("C");
        var firstPress = DisplayMsg.PressAgainToQuit(host.QuitRoutes);
        Assert.Equal(2, firstPress.Count);
        var sentences = new Dictionary<string, LocalizedText>
        {
            ["first press, long"] = firstPress[0],
            ["first press, short"] = firstPress[1],
            ["the atlas and Quit"] = DisplayMsg.AtlasAndQuitKeysText(host.QuitRoutes, help),
            ["the key that quits"] = SessionMsg.KeyThatQuitsText(host.QuitRoutes),
            ["without F-keys"] = SessionMsg.WithoutFKeysText(host.QuitRoutes, menu),
            ["no terminal identified"] = SessionMsg.NoTerminalIdentifiedText(host.QuitRoutes),
        };
        var before = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Baseline", "advertised-texts.tsv")).Select(line => line.Split('\t'))
            .Where(row => row[1] == routes).ToDictionary(row => row[0], row => row[2].Replace("Backspace", "Bksp", StringComparison.Ordinal));
        Assert.Equal(before.Keys.Order(StringComparer.Ordinal), sentences.Keys.Order(StringComparer.Ordinal));
        foreach (var (name, sentence) in sentences) Assert.Equal(before[name], host.Advertise(sentence.ToSegments()).ToString());
    }

    /// <summary>
    /// The narrowest step of a key row is written for 60 columns with its own keys. The way that a key goes on a host can be
    /// longer, and the row then drops items from its middle: the key that leaves the page stays on the screen.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("Apple_Terminal")]
    [InlineData("", "KONSOLE_VERSION")]
    [InlineData("", "GNOME_TERMINAL_SCREEN")]
    [InlineData("", "ZELLIJ")]
    [InlineData("", "GNOME_TERMINAL_SCREEN", "ZELLIJ")]
    [InlineData("", "STY")]
    public void The_way_out_stays_at_sixty_columns(string program, params string[] variables)
    {
        using var scope = Loc.UseForTest("en", keyNames: KeyNameUse.Terminal);
        var host = TerminalHost.Detect(name => variables.Contains(name) ? "1" : name == "TERM_PROGRAM" ? program : null,
            kittyKeyboard: true, macOS: program.Length > 0);
        var lost = new List<string>();
        foreach (var message in CatalogForTests.All("FileCat.Terminal").Where(message => message.Role == "hint"))
            foreach (string variant in message.VariantKeys)
            {
                var narrowest = CatalogForTests.Sample(message, variant, message.Steps).ToSegments();
                if (!narrowest.Any(IsWayOut) || TerminalText.Width(narrowest.ToString()) > 60) continue;
                var row = host.Advertise(narrowest);
                if (TerminalText.Width(row.ToString()) > 60) row = HintRow.Fit(HintRow.Split(row), 60);
                if (!row.Any(IsWayOut)) lost.Add($"{message.Id}{variant}: {row}");
            }
        Assert.Empty(lost);

        static bool IsWayOut(TextSegment segment) => segment.Key is { Key: "Escape", Mods: KeyMods.None };
    }

    [Fact]
    public void Row_width_is_measured_with_routed_key_names()
    {
        using var scenario = new TerminalScenarioSession(9_220_000);
        LocalizedText[] steps = [Keys("F1", "F3", "F10"), Keys("F3", "F4")];
        string wide = "F1, F3, and F10";
        scenario.Session.Host = Host();
        Assert.Equal(wide, scenario.Session.FitKeys(wide.Length, steps).ToString());
        // The route of a key that this terminal keeps is longer, so the same row does not fit any more.
        scenario.Session.Host = Host("GNOME_TERMINAL_SCREEN");
        Assert.Equal("?, F3, and Ctrl+Q twice", scenario.Session.Host.Advertise(steps[0].ToSegments()).ToString());
        Assert.Equal("F3 and F4", scenario.Session.FitKeys(wide.Length, steps).ToString());

        static LocalizedText Keys(params string[] keys) => Fmt.List(keys.Select(key => LocalizedText.Of(MessageArg.Key(KeyChord.Parse(key)))), ListKind.And);
    }

    [Fact]
    public void Two_keys_for_one_action_show_each_distinct_name_once()
    {
        var terminal = Host("WT_SESSION");
        Assert.Equal("Alt+W adds the selection", Shown(terminal, Keys("Alt+W", "Ctrl+Shift+W") + " adds the selection"));
        Assert.Equal("Bksp opens the folder above", Shown(Host("KONSOLE_VERSION"), Keys("Back", "Ctrl+PageUp") + " opens the folder above"));
        // A route of its own stays beside the other key.
        Assert.Equal("F8 or the C menu copies", Shown(terminal, Keys("F8", "Ctrl+Shift+C") + " copies"));
        // A key without a route leaves, and with it the word that joined it.
        Assert.Equal("F8 copies", Shown(terminal, Keys("F8", "F11") + " copies"));
        Assert.Equal("F8, Del, or Enter copies", Shown(terminal, Keys("F8", "Delete", "F11", "Enter") + " copies"));

        static string Keys(params string[] keys) => string.Concat(Fmt.List(keys.Select(key => LocalizedText.Of(MessageArg.Key(KeyChord.Parse(key)))), ListKind.Or)
            .ToSegments().Select(part => part.Key is { } key ? "{" + key + "}" : part.Text));
    }
}
