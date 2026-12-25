using FileCat.Core.Commands;
using FileCat.Core.Resources;

namespace FileCat.Core.Localization;

/// <summary>Where a key's name stands.</summary>
public enum KeyNameUse
{
    /// <summary>In a window: a menu, a tooltip, a sentence.</summary>
    Display,

    /// <summary>In a row of filecat-tui, where a name has to be short.</summary>
    Terminal,

    /// <summary>In a text that a screen reader speaks, where a name is never a sign.</summary>
    Spoken,
}

/// <summary>
/// What a language calls the keys. The names come from <c>lang/keynames.json</c> and are for people alone: a stored shortcut
/// is written with <see cref="KeyChord.ToInvariantString"/>.
/// </summary>
public static class KeyNames
{
    /// <summary>The names that this process shows. filecat-tui sets its own when it starts.</summary>
    public static KeyNameUse DefaultUse
    {
        get => Loc.Current.KeyNames;
        set => Loc.SetProcess(keyNames: value);
    }

    [DisplayText]
    public static string Display(KeyChord chord) => Display(chord, DefaultUse);

    [DisplayText]
    public static string Display(KeyChord chord, KeyNameUse use) => Display(chord, Loc.Language, use);

    /// <summary>The modifiers and the key joined by "+", for example "Ctrl+Shift+PgUp".</summary>
    [DisplayText]
    public static string Display(KeyChord chord, UiLanguage language, KeyNameUse use) => Display(chord, language, use, Loc.Host);

    internal static string Display(KeyChord chord, UiLanguage language, KeyNameUse use, HostSystem system)
    {
        return Held(KeyMods.Ctrl, "Ctrl") + Held(KeyMods.Alt, "Alt") + Held(KeyMods.Shift, "Shift") + Held(KeyMods.Meta, "Meta") + Name(chord.Key ?? "");

        string Held(KeyMods modifier, string key) => chord.Mods.HasFlag(modifier) ? Name(key) + "+" : "";
        string Name(string key) => language.KeyNames.Find(key, use, system);
    }

    /// <summary>
    /// Stored chords as a person reads them, with commas between them; <see cref="SplitDisplay"/> cuts such a list. A text that
    /// is no chord stays as it is.
    /// </summary>
    [DisplayText]
    internal static string DisplayList(IEnumerable<string> stored) =>
        string.Join(", ", stored.Select(text => KeyChord.TryParse(text, out var chord) ? Display(chord) : text));

    /// <summary>
    /// Reads a chord that a person has written: with the names that FileCat shows, in the language of the interface or in
    /// English and those of every system, or with those that a stored shortcut may have. A shown name comes first, so that what
    /// is shown is read back as the same key.
    /// </summary>
    public static bool TryParseDisplay(string? text, out KeyChord chord)
    {
        if (ReadShown(text ?? "", out chord, out string rest)) return true;

        // A key that no table names, or a name that only a stored shortcut has.
        var held = chord.Mods;
        if (!KeyChord.TryParse(rest, out chord)) return false;
        chord = chord with { Mods = chord.Mods | held };
        return true;
    }

    /// <summary>
    /// The chords of a list that a person has written, with commas between them. The comma is also what one key is called: it is
    /// the key where a chord ends with it and another comma or the end follows.
    /// </summary>
    internal static IReadOnlyList<string> SplitDisplay(string list)
    {
        var chords = new List<string>();
        for (int start = 0; start < list.Length;)
        {
            int comma = list.IndexOf(',', start), end = comma < 0 ? list.Length : comma;
            if (comma >= 0 && list.AsSpan(comma + 1).TrimStart() is [] or [',', ..] && ReadShown(list[start..(comma + 1)], out _, out _))
            {
                end = comma + 1;
                comma = list.IndexOf(',', end);
            }
            if (list[start..end].Trim() is { Length: > 0 } chord) chords.Add(chord);
            start = comma < 0 ? list.Length : comma + 1;
        }
        return chords;
    }

    /// <summary>Reads modifiers and a key that the tables name. What is not read is the rest, and the chord then has the modifiers alone.</summary>
    private static bool ReadShown(string text, out KeyChord chord, out string rest)
    {
        KeyNameTable own = Loc.Language.KeyNames, english = LanguageRegistry.English.KeyNames;
        var held = KeyMods.None;
        for (rest = KeyNameTable.Comparable(text); ;)
        {
            if (Called(rest) is { } key && ModifierOf(key) == KeyMods.None)
            {
                chord = new KeyChord(key, held);
                return true;
            }
            int plus = rest.IndexOf('+');
            var modifier = plus > 0 && Called(rest[..plus]) is { } name ? ModifierOf(name) : KeyMods.None;
            if (modifier == KeyMods.None)
            {
                chord = new KeyChord("", held);
                return false;
            }
            held |= modifier;
            rest = rest[(plus + 1)..];
        }

        string? Called(string name) => own.KeyCalled(name, Loc.Host) ?? english.KeyCalled(name, Loc.Host);
        static KeyMods ModifierOf(string key) => key switch
        {
            "Ctrl" => KeyMods.Ctrl,
            "Alt" => KeyMods.Alt,
            "Shift" => KeyMods.Shift,
            "Meta" => KeyMods.Meta,
            _ => KeyMods.None,
        };
    }

    /// <summary>The chord of a catalog, written as <see cref="KeyChord.ToInvariantString"/> writes it.</summary>
    /// <exception cref="FormatException">The text is no such form.</exception>
    // l10n: technical (a mistake in code that no user can cause)
    public static KeyChord Chord(string invariant) => TryChord(invariant, out var chord)
        ? chord
        : throw new FormatException($"'{invariant}' is not the invariant form of a key chord.");

    internal static bool TryChord(string? invariant, out KeyChord chord) => KeyChord.TryParse(invariant, out chord) && chord.ToInvariantString() == invariant;
}

/// <summary>
/// One language's names of the keys and of the four modifiers. A name that the language does not give is the English one, and
/// a key without either has its canonical name.
/// </summary>
internal sealed class KeyNameTable(IReadOnlyList<KeyNameEntry> entries)
{
    private Dictionary<string, KeyNameEntry> Entries => field ??= entries.DistinctBy(e => e.Key).ToDictionary(e => e.Key);

    /// <summary>The keys and modifiers that the table itself names.</summary>
    internal IReadOnlyCollection<string> Keys => Entries.Keys;

    /// <param name="key">The canonical name of a key, or "Ctrl", "Alt", "Shift" or "Meta".</param>
    public string Find(string key, KeyNameUse use, HostSystem system)
    {
        var own = Entries.GetValueOrDefault(key);
        var english = LanguageRegistry.English.KeyNames.Entries.GetValueOrDefault(key);
        string? shown = Shown(own, system), shownInEnglish = Shown(english, system);
        return use switch
        {
            KeyNameUse.Terminal => own?.Terminal ?? english?.Terminal ?? shownInEnglish,
            KeyNameUse.Spoken => Spoken(own, system) ?? (IsSpeakable(shown) ? shown : Spoken(english, system)) ?? shown ?? shownInEnglish,
            _ => shown ?? shownInEnglish,
        } ?? DisplayNameEscaping.Escape(key); // it can be any text of a settings file
    }

    /// <summary>
    /// The canonical name of the key or modifier that the table gives a name, or null. A name of this system comes before those
    /// of the others; the spoken ones do not count.
    /// </summary>
    /// <param name="name">A name as <see cref="Comparable"/> writes it.</param>
    public string? KeyCalled(string name, HostSystem system)
    {
        return (Entries.Values.FirstOrDefault(e => IsName(Shown(e, system)) || IsName(e.Terminal))
            ?? Entries.Values.FirstOrDefault(e => IsName(e.Name) || IsName(e.Windows) || IsName(e.Linux) || IsName(e.MacOS)))?.Key;

        bool IsName(string? own) => own is not null && string.Equals(Comparable(own), name, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A name or a chord without the spaces that do not count.</summary>
    public static string Comparable(string text) => string.Join('+', CatalogNames.Composed(text).Split('+', StringSplitOptions.TrimEntries));

    private static string? Shown(KeyNameEntry? entry, HostSystem system) => system switch
    {
        HostSystem.Windows => entry?.Windows,
        HostSystem.MacOS => entry?.MacOS,
        _ => entry?.Linux,
    } ?? entry?.Name;

    private static string? Spoken(KeyNameEntry? entry, HostSystem system) => (system == HostSystem.MacOS ? entry?.SpokenMacOS : null) ?? entry?.Spoken;

    /// <summary>A name with a sign in it, such as "Num+", is not spoken.</summary>
    private static bool IsSpeakable(string? name) => name is not null && name.All(c => char.IsLetterOrDigit(c) || c == ' ');
}
