extern alias tool;

using System.Text.Json;
using FileCat.Core.Commands;
using FileCat.Core.Localization;
using FileCat.Localization.Tests.Support;
using tool::FileCat.Localization.Tool;

namespace FileCat.Localization.Tests;

/// <summary>What the languages call the keys (<c>docs/design/localization/FORMATTING.md</c> §11).</summary>
public sealed class KeyNamesTests
{
    private const KeyMods All = KeyMods.Ctrl | KeyMods.Alt | KeyMods.Shift | KeyMods.Meta;
    private static readonly HostSystem[] Systems = [HostSystem.Windows, HostSystem.Linux, HostSystem.MacOS];

    /// <summary>The keys whose canonical names are what people call them.</summary>
    private static readonly string[] PlainKeys =
        [.. Enumerable.Range('A', 26).Select(c => ((char)c).ToString()), .. Enumerable.Range(1, 24).Select(n => $"F{n}"), "Enter", "Tab", "Space", "Home", "End"];

    private static readonly string[] NamedKeys =
        ["Escape", "Back", "Insert", "Delete", "PageUp", "PageDown", "Up", "Down", "Left", "Right", "Add", "Subtract", "Multiply", "Divide", "Backslash", "Backtick", "Comma", "OemPeriod", "Tilde",
         .. Enumerable.Range(0, 10).Select(n => $"D{n}")];

    /// <summary>The keys that every table has to be able to speak (<c>FORMATTING.md</c> §11.3), and the modifiers.</summary>
    private static readonly string[] SpokenKeys =
        ["Ctrl", "Alt", "Shift", "Meta", "Enter", "Escape", "Tab", "Space", "Back", "Delete", "Insert", "Home", "End", "PageUp", "PageDown", "Up", "Down", "Left", "Right"];

    private static readonly string[] Arrows = ["Up", "Down", "Left", "Right"];

    /// <summary>The tables of <c>lang/keynames.json</c>. Each is the language's own, also before the language is registered.</summary>
    private static readonly IReadOnlyList<UiLanguage> OfTheProduct = Read();

    [Fact]
    public void The_file_has_a_table_for_English_and_each_of_the_eleven_languages() =>
        Assert.Equal(["en", "es", "pt-BR", "de", "fr", "cs", "pl", "sk", "uk", "ru", "zh-Hans", "he"], OfTheProduct.Select(l => l.Id));

    [Fact]
    public void Every_default_chord_has_a_name_in_every_table()
    {
        var chords = CommandRegistry.CreateDefault().All.SelectMany(c => c.DefaultGestures).Distinct().Select(KeyChord.Parse).ToList();
        Assert.True(chords.Count > 100, $"The default key map has {chords.Count} chords.");

        foreach (var (language, system) in Tables())
            foreach (var chord in chords)
            {
                string shown = Name(chord.Key, language, KeyNameUse.Display, system), spoken = Name(chord.Key, language, KeyNameUse.Spoken, system);
                Assert.True(shown != chord.Key || PlainKeys.Contains(chord.Key) || Arrows.Contains(chord.Key) || chord.Key == "Apps", $"{language}: {chord.Key} has no name.");
                Assert.True(spoken.All(c => char.IsLetterOrDigit(c) || c is ' ' or '’' or '-'), $"{language}: {chord.Key} is spoken as “{spoken}”.");
            }
    }

    /// <summary>A table falls back to the English one key by key, so the English one names every key whose canonical name is none that people use.</summary>
    [Fact]
    public void English_table_has_every_key()
    {
        Assert.Empty(NamedKeys.Except(OfTheProduct[0].KeyNames.Keys));
        var others = OfTheProduct.Skip(1).SelectMany(l => l.KeyNames.Keys).Distinct().Except(NamedKeys).Except(["Ctrl", "Alt", "Shift", "Meta"]);
        // What English calls as the program does, with the names of some keyboards for them.
        Assert.Equal(["Apps", "CapsLock", "End", "Enter", "Home", "NumLock", "Pause", "PrintScreen", "Space", "Tab"], others.Order(StringComparer.Ordinal));
    }

    /// <summary>A screen reader says words: no sign, no abbreviation, and in another language no English word where the tables have one.</summary>
    [Fact]
    public void Every_table_speaks_the_named_keys_in_words()
    {
        foreach (var (language, system) in Tables())
            foreach (string key in SpokenKeys)
            {
                string spoken = language.KeyNames.Find(key, KeyNameUse.Spoken, system);
                Assert.True(spoken.All(c => char.IsLetterOrDigit(c) || c is ' ' or '’' or '-') && spoken is not ("Del" or "Ins" or "PgUp" or "PgDn"), $"{language}: {key} is spoken as “{spoken}”.");
                if (Arrows.Contains(key) && IsTranslated(language)) Assert.NotEqual(OfTheProduct[0].KeyNames.Find(key, KeyNameUse.Spoken, system), spoken);
            }
    }

    /// <summary>filecat-tui shows the short English names in every language, and the arrows as signs.</summary>
    [Fact]
    public void Every_table_leaves_the_terminal_its_names()
    {
        string[] signs = [((char)0x2191).ToString(), ((char)0x2193).ToString(), ((char)0x2190).ToString(), ((char)0x2192).ToString()];
        foreach (var (language, system) in Tables().Where(t => IsTranslated(t.Language)))
        {
            Assert.Equal(signs, Arrows.Select(key => language.KeyNames.Find(key, KeyNameUse.Terminal, system)));
            var rest = PlainKeys.Concat(NamedKeys).Concat(["Ctrl", "Alt", "Shift", "Meta"]).Except(Arrows).ToList();
            Assert.Equal(rest.Select(key => OfTheProduct[0].KeyNames.Find(key, KeyNameUse.Terminal, system)), rest.Select(key => language.KeyNames.Find(key, KeyNameUse.Terminal, system)));
        }
    }

    /// <summary>The test languages have the English key names.</summary>
    private static bool IsTranslated(UiLanguage language) => language.Id is not "en" && !language.Id.StartsWith("qps", StringComparison.Ordinal);

    [Fact]
    public void No_two_keys_share_a_name()
    {
        foreach (var (language, system) in Tables())
            foreach (var use in Enum.GetValues<KeyNameUse>())
            {
                var shared = PlainKeys.Concat(NamedKeys).GroupBy(k => Name(k, language, use, system)).Where(g => g.Count() > 1).Select(g => $"{language}, {use}, {system}: {string.Join(" and ", g)} are “{g.Key}”");
                Assert.Empty(shared);
                Assert.Equal(4, new[] { "Ctrl", "Alt", "Shift", "Meta" }.Select(m => language.KeyNames.Find(m, use, system)).Distinct().Count());
            }
    }

    /// <summary>
    /// The English names are those that FileCat 1.2.0 showed. The file was written by its code: the canonical form of a chord,
    /// its name on Windows and Linux, and its name on macOS.
    /// </summary>
    [Fact]
    public void English_table_equals_KeyChord_DisplayNames()
    {
        var lines = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Baseline", "key-display-names.tsv"))
            .Select(line => line.Split('\t').Select(field => field.Replace(@"\\", @"\", StringComparison.Ordinal)).ToArray()).ToList();
        foreach (string[] line in lines)
            Assert.Equal([line[1], line[1], line[2]],
                Systems.Select(system => KeyNames.Display(KeyNames.Chord(line[0]), LanguageRegistry.English, KeyNameUse.Display, system)));

        // Every key with a name of its own is in the file, and so is every modifier.
        var chords = lines.Select(line => KeyNames.Chord(line[0])).ToList();
        Assert.Empty(NamedKeys.Except(chords.Select(chord => chord.Key)));
        Assert.Equal(All, chords.Aggregate(KeyMods.None, (held, chord) => held | chord.Mods));
    }

    [Fact]
    public void Modifier_order_and_joiner_per_language()
    {
        Assert.Equal("Ctrl+Alt+Shift+Meta+PgUp", Everything("en"));
        Assert.Equal("Strg+Alt+Umschalt+Meta+PgUp", Everything("de")); // a name that a table does not give is the English one
        Assert.Equal("Ctrl+Alt+Maj+Meta+PgUp", Everything("fr"));
        Assert.Equal("Strg+Entf", Shown("Ctrl+Delete", "de"));
        Assert.Equal("Shift+Mezerník", Shown("Shift+Space", "cs"));
        Assert.Equal("F5", Shown("F5", "cs"));

        // The tables of the product.
        var german = OfTheProduct.Single(l => l.Id == "de");
        var chord = KeyNames.Chord("Ctrl+Alt+Shift+Meta+PageUp");
        Assert.Equal(["Strg+Alt+Umschalt+Win+Bild-auf", "Strg+Alt+Umschalt+Super+Bild-auf", "Ctrl+Alt+Umschalt+Cmd+Bild-auf"],
            Systems.Select(system => KeyNames.Display(chord, german, KeyNameUse.Display, system)));
        Assert.Equal(["Steuerung+Alt+Umschalt+Windows+Bild auf", "Steuerung+Alt+Umschalt+Windows+Bild auf", "Control+Alt+Umschalt+Befehlstaste+Bild auf"],
            Systems.Select(system => KeyNames.Display(chord, german, KeyNameUse.Spoken, system)));

        static string Everything(string language) => Shown("Ctrl+Alt+Shift+Meta+PageUp", language);
        static string Shown(string chord, string language) => KeyNames.Display(KeyNames.Chord(chord), SeedLanguages.Of(language), KeyNameUse.Display, HostSystem.Windows);
    }

    [Fact]
    public void macOS_uses_its_own_modifier_names()
    {
        var chord = KeyNames.Chord("Shift+Meta+Add");

        Assert.Equal(["Shift+Meta+Num+", "Shift+Meta+Num+", "Shift+Cmd+Num+"], Systems.Select(s => KeyNames.Display(chord, LanguageRegistry.English, KeyNameUse.Display, s)));
        Assert.Equal(["Shift+Windows key+Numpad Plus", "Shift+Windows key+Numpad Plus", "Shift+Command+Numpad Plus"], Systems.Select(s => KeyNames.Display(chord, LanguageRegistry.English, KeyNameUse.Spoken, s)));

        // A table can name a key for one system alone.
        var language = new SampleMessages("""
            "Any": { "text": "Any text will do", "role": "status" }
            """).Language("en");
        Assert.Equal(["Num +", "KP+", "Num+"], Systems.Select(s => language.KeyNames.Find("Add", KeyNameUse.Display, s)));
    }

    [Fact]
    public void Terminal_has_short_names_of_its_own()
    {
        Assert.Equal("Ctrl+Bksp", KeyNames.Display(KeyNames.Chord("Ctrl+Back"), LanguageRegistry.English, KeyNameUse.Terminal));
        Assert.Equal("Ctrl+Backspace", KeyNames.Display(KeyNames.Chord("Ctrl+Back"), LanguageRegistry.English, KeyNameUse.Display));
        Assert.Equal("Bksp", KeyNames.Display(KeyNames.Chord("Back"), SeedLanguages.Of("de"), KeyNameUse.Terminal));
        using var scope = Loc.UseForTest(LanguageRegistry.English, keyNames: KeyNameUse.Terminal);
        Assert.Equal("Bksp", KeyNames.Display(KeyNames.Chord("Back")));
        Assert.Equal("Bksp", LocalizedText.Of(MessageArg.Key(KeyNames.Chord("Back"))));
    }

    [Fact]
    public void Spoken_name_falls_back_to_the_display_name()
    {
        Assert.Equal("Mezerník", Spoken("Space", "cs")); // no spoken name, and one that can be spoken as it is
        Assert.Equal("Entf", Spoken("Delete", "de"));
        Assert.Equal("Escape", Spoken("Escape", "de")); // nothing of its own at all
        Assert.Equal("Numpad Plus", Spoken("Add", "de"));
        Assert.Equal("F5", Spoken("F5", "de"));
        Assert.Equal("Control+Period", KeyNames.Display(KeyNames.Chord("Ctrl+OemPeriod"), LanguageRegistry.English, KeyNameUse.Spoken));

        static string Spoken(string key, string language) => Name(key, SeedLanguages.Of(language), KeyNameUse.Spoken, HostSystem.Windows);
    }

    /// <summary>What a person may write for a shortcut: what FileCat shows, in the language of the interface or in English, and what is stored.</summary>
    [Fact]
    public void Written_chord_reads_back_in_every_form()
    {
        using (Loc.UseForTest(SeedLanguages.Of("de")))
        {
            Assert.All(["Strg+Entf", "strg+entf", " Strg + Entf ", "Ctrl+Entf", "Ctrl+Del", "Control+Delete", "CTRL+DEL"], text => Reads(text, "Ctrl+Delete"));
            Assert.All(["Strg+Umschalt+F5", "Umschalt+Strg+F5", "Shift+Strg+F5", "Ctrl+Shift+F5"], text => Reads(text, "Ctrl+Shift+F5"));
            Assert.All(["Strg+Num+", "Ctrl+Num +", "Strg+Add"], text => Reads(text, "Ctrl+Add"));
            Reads("Strg+P", "Ctrl+P");
            Reads("Strg+MediaStop", "Ctrl+MediaStop"); // any other word is the name of a key, as in a stored shortcut
            Refuses("Strg+", "", " ", null, "Entf+Strg", "Foo+Entf");
        }
        using (Loc.UseForTest(SeedLanguages.Of("cs")))
        {
            Reads("Shift+Mezerník", "Shift+Space");
            Reads("shift+mezerni" + (char)0x0301 + "k", "Shift+Space"); // the accent as a character of its own
            Refuses("Strg+Entf");
        }

        // The names of the other systems and those of the terminal are known too: a file or a page may show them.
        using (Loc.UseForTest("en"))
            Assert.All(["Cmd+Backspace", "Meta+Bksp", "Win+Back"], text => Reads(text, "Meta+Back"));
    }

    /// <summary>Every default chord reads back from the name it is shown by, in every language and use but the spoken one.</summary>
    [Fact]
    public void Shown_chord_reads_back()
    {
        var chords = CommandRegistry.CreateDefault().All.SelectMany(c => c.DefaultGestures).Select(KeyChord.Parse).Distinct().ToList();
        foreach (var language in OfTheProduct)
        {
            using var scope = Loc.UseForTest(language);
            foreach (var chord in chords)
                foreach (var use in new[] { KeyNameUse.Display, KeyNameUse.Terminal })
                    Reads(KeyNames.Display(chord, use), chord.ToInvariantString());
        }
    }

    /// <summary>Several chords stand in one line with commas between them, and the comma is a key as well.</summary>
    [Fact]
    public void Written_list_is_cut_at_the_commas_that_are_no_keys()
    {
        using var scope = Loc.UseForTest("en");
        Cuts("F5, Ctrl+C", "F5", "Ctrl+C");
        Cuts("Ctrl+,", "Ctrl+,");
        Cuts("Ctrl+,, F5", "Ctrl+,", "F5");
        Cuts("F5, Ctrl+,", "F5", "Ctrl+,");
        Cuts(",", ",");
        Cuts("F5,", "F5");
        Cuts(" F5 ,, F6 ", "F5", "F6");
        Cuts("Ctrl+Comma, Ctrl+.", "Ctrl+Comma", "Ctrl+.");
        Cuts("");
        Cuts(" , ", ",");

        static void Cuts(string list, params string[] chords) => Assert.Equal(chords, KeyNames.SplitDisplay(list));
    }

    private static void Reads(string? text, string invariant)
    {
        Assert.True(KeyNames.TryParseDisplay(text, out var chord), $"“{text}” is no chord.");
        Assert.Equal(invariant, chord.ToInvariantString());
    }

    private static void Refuses(params string?[] texts) =>
        Assert.All(texts, text => Assert.False(KeyNames.TryParseDisplay(text, out var chord), $"“{text}” is read as {chord.ToInvariantString()}."));

    [Theory]
    [InlineData("F5", true)]
    [InlineData("Ctrl+Alt+Shift+Meta+PageUp", true)]
    [InlineData("Ctrl+Add", true)]
    [InlineData("D1", true)]
    [InlineData("OemPeriod", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("Ctrl+PgUp", false)]
    [InlineData("ctrl+PageUp", false)]
    [InlineData("Shift+Ctrl+A", false)]
    [InlineData("Ctrl+a", false)]
    [InlineData("Num+", false)]
    [InlineData("1", false)]
    [InlineData(" F5", false)]
    public void Chord_parses_the_invariant_form_and_throws_for_anything_else(string? text, bool isInvariantForm)
    {
        if (isInvariantForm) Assert.Equal(text, KeyNames.Chord(text!).ToInvariantString());
        else Assert.Throws<FormatException>(() => KeyNames.Chord(text!));
    }

    /// <summary>The chords of the default key map survive the form in which a record keeps them.</summary>
    [Fact]
    public void Invariant_form_reads_back()
    {
        foreach (string gesture in CommandRegistry.CreateDefault().All.SelectMany(c => c.DefaultGestures))
        {
            var chord = KeyChord.Parse(gesture);
            Assert.Equal(chord, KeyNames.Chord(chord.ToInvariantString()));
        }
    }

    /// <summary>The tables of the file and the languages of this build, each on every system.</summary>
    private static IEnumerable<(UiLanguage Language, HostSystem System)> Tables() => OfTheProduct.Concat(LanguageRegistry.All).SelectMany(l => Systems.Select(s => (l, s)));

    private static List<UiLanguage> Read()
    {
        using var file = JsonDocument.Parse(File.ReadAllText(Path.Combine(Repository.FindRoot(AppContext.BaseDirectory)!, "lang", "keynames.json")));
        return [.. file.RootElement.GetProperty("tables").EnumerateObject().Select(table => new UiLanguage(new RegistryEntry
        {
            Id = table.Name,
            Enabled = true,
            KeyNames = [.. table.Value.GetProperty("modifiers").EnumerateObject().Concat(table.Value.GetProperty("keys").EnumerateObject()).Select(Entry)],
        }))];

        static KeyNameEntry Entry(JsonProperty key)
        {
            return new KeyNameEntry(key.Name, Text("name")!)
            {
                Windows = Text("windows"),
                Linux = Text("linux"),
                MacOS = Text("macos"),
                Terminal = Text("terminal"),
                Spoken = Text("spoken"),
                SpokenMacOS = Text("spokenMacos"),
            };

            string? Text(string member) => key.Value.TryGetProperty(member, out var value) ? value.GetString() : null;
        }
    }

    private static string Name(string key, UiLanguage language, KeyNameUse use, HostSystem system) => KeyNames.Display(new KeyChord(key, KeyMods.None), language, use, system);
}
