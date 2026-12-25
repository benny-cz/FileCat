using FileCat.Core.Commands;

namespace FileCat.Core.Tests;

/// <summary>
/// How a key chord is stored: in canonical names, the same on every system and in every language. What earlier versions
/// wrote is read as well: they stored the names that people see (<c>docs/design/localization/FORMATTING.md</c> §11).
/// </summary>
public sealed class KeyChordStoredFormTests
{
    /// <summary>
    /// What FileCat 1.2.0 called its chords: the canonical form, the name on Windows and Linux, and the name on macOS.
    /// The file was written by the code that wrote settings then.
    /// </summary>
    private static (string Canonical, string Name, string MacName)[] Written() =>
    [
        .. File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Baseline", "key-display-names.tsv")).Select(line =>
        {
            string[] fields = [.. line.Split('\t').Select(field => field.Replace(@"\\", @"\", StringComparison.Ordinal))];
            return (fields[0], fields[1], fields[2]);
        }),
    ];

    private static KeyChord[] DefaultChords() =>
        [.. CommandRegistry.CreateDefault().All.SelectMany(command => command.DefaultGestures).Select(KeyChord.Parse).Distinct()];

    [Fact]
    public void Every_default_chord_round_trips()
    {
        foreach (var chord in DefaultChords()) Assert.Equal(chord, KeyChord.Parse(chord.ToInvariantString()));
    }

    /// <summary>Every other word that names a key or a modifier, in any case.</summary>
    [Fact]
    public void Every_alias_parses()
    {
        (string Alias, string Key)[] keys =
        [
            ("PgUp", "PageUp"), ("PgDn", "PageDown"), ("PageDn", "PageDown"), ("Del", "Delete"), ("Ins", "Insert"), ("Esc", "Escape"), ("Return", "Enter"),
            ("Backspace", "Back"), ("BkSp", "Back"), ("Num+", "Add"), ("Num-", "Subtract"), ("Num*", "Multiply"), ("Num/", "Divide"), ("Gray+", "Add"),
            ("Gray-", "Subtract"), ("Gray*", "Multiply"), ("Gray/", "Divide"), (@"\", "Backslash"), ("`", "Backtick"), (",", "Comma"), (".", "OemPeriod"),
            ("~", "Tilde"), ("Spacebar", "Space"), .. Enumerable.Range(0, 10).Select(digit => ($"{digit}", $"D{digit}")),
        ];
        foreach (var (alias, key) in keys)
            foreach (string text in new[] { alias, alias.ToLowerInvariant(), alias.ToUpperInvariant() })
            {
                Assert.Equal(new KeyChord(key, KeyMods.None), KeyChord.Parse(text));
                Assert.Equal(new KeyChord(key, KeyMods.Ctrl | KeyMods.Shift), KeyChord.Parse("Ctrl+Shift+" + text));
            }

        (string Alias, KeyMods Modifier)[] modifiers =
            [("Control", KeyMods.Ctrl), ("Cmd", KeyMods.Meta), ("Win", KeyMods.Meta), ("Super", KeyMods.Meta), ("ctrl", KeyMods.Ctrl), ("SHIFT", KeyMods.Shift), ("alt", KeyMods.Alt)];
        foreach (var (alias, modifier) in modifiers) Assert.Equal(new KeyChord("F5", modifier), KeyChord.Parse(alias + "+F5"));
    }

    [Fact]
    public void Strings_written_by_1_2_0_parse()
    {
        var written = Written();
        Assert.True(written.Length > 150, $"{written.Length} chords.");
        foreach (var (canonical, name, macName) in written)
        {
            var chord = KeyChord.Parse(canonical);
            Assert.Equal(canonical, chord.ToInvariantString());
            Assert.Equal(chord, KeyChord.Parse(name));
            Assert.Equal(chord, KeyChord.Parse(macName));
        }

        // The file has the chords that 1.2.0 had by default: a newer default chord was never written by it.
        Assert.Contains("Ctrl+PageDown", written.Select(line => line.Canonical));
    }

    [Fact]
    public void Invariant_form_is_ASCII_and_stable()
    {
        foreach (string text in DefaultChords().Select(chord => chord.ToInvariantString()).Concat(Written().Select(line => line.Canonical)))
        {
            Assert.All(text, character => Assert.InRange(character, '!', '~'));
            Assert.Equal(text, KeyChord.Parse(text).ToInvariantString());
        }
        Assert.Equal("Ctrl+Alt+Shift+Meta+PageUp", new KeyChord("PageUp", KeyMods.Meta | KeyMods.Shift | KeyMods.Alt | KeyMods.Ctrl).ToInvariantString());
    }
}
