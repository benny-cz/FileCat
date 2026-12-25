using System.Text;

namespace FileCat.Localization.Tool;

/// <summary>
/// The longest value of each placeholder type in one language (<c>FORMATTING.md</c> §12), which the length rules put in a
/// placeholder's place. Only the length counts: every unit that the table does not spell is the letter m.
/// </summary>
/// <param name="translations">The language's texts; without it, and where it has none, the English ones count.</param>
internal sealed class Samples(SourceSet set, Language language, Translation? translations = null)
{
    private enum Use { Display, Terminal, Spoken }

    private const int LongestMessage = 60;
    private const string Units = "Core.Units.", Lists = "Core.Lists.";
    private const string CommandChord = "Ctrl+Shift+F12";
    private static readonly string[] ThreeModifiers = ["Ctrl", "Alt", "Shift"];
    private static readonly string[] SpokenRoles = ["accessibleName", "accessibleHelp", "announcement"];

    private readonly IReadOnlyDictionary<string, KeyNameEntry> _own = KeyNameTables.ByKey(set.KeyNames, language.KeyNames);
    private readonly IReadOnlyDictionary<string, KeyNameEntry> _english = KeyNameTables.ByKey(set.KeyNames, set.English.KeyNames);

    /// <summary>
    /// Null when the repository lacks the texts that the value is made of. An example that is longer counts instead, except
    /// for a name, a path and a text, which FileCat cuts to their length.
    /// </summary>
    public string? Longest(SourceMessage message, Placeholder placeholder)
    {
        int longest = placeholder.Max ?? PlaceholderType.Of(placeholder.Kind).Max;
        string? sample = placeholder.Kind switch
        {
            PlaceholderKind.Name => Filled("Annual-report-2026-final-revised-", "-v12.xlsx", longest),
            PlaceholderKind.Path => Filled(@"C:\Work\Documents\…\", "Annual-report-2026-final.xlsx", longest),
            PlaceholderKind.Text => Filled("", "", longest),
            PlaceholderKind.Code => placeholder.Example ?? "0x8007045D-ABCDE",
            PlaceholderKind.Msg => TypedWord(message, placeholder) ?? placeholder.Example ?? Filled("", "", LongestMessage),
            PlaceholderKind.Command => placeholder.Example ?? Chord(CommandChord, UseIn(message)),
            PlaceholderKind.Count or PlaceholderKind.Number or PlaceholderKind.Ordinal => "9,999,999,999",
            PlaceholderKind.Percent => "100 %",
            PlaceholderKind.Size => Size(),
            PlaceholderKind.Rate => Shown(Units + "Rate", Size()),
            PlaceholderKind.Duration => Duration(),
            PlaceholderKind.TimeLeft => Shown(Units + "TimeAbout", Duration()),
            PlaceholderKind.Date => "31.12.2026",
            PlaceholderKind.Time => "11:59:59 PM",
            PlaceholderKind.DateTime => "12/31/2026 11:59:59 PM",
            PlaceholderKind.Key => Key(placeholder, UseIn(message)),
            _ => null,
        };
        bool hasFixedLength = placeholder.Kind is PlaceholderKind.Name or PlaceholderKind.Path or PlaceholderKind.Text or PlaceholderKind.Msg;
        return sample is null || hasFixedLength ? sample : Longer(sample, placeholder.Example ?? "");
    }

    private string? Size() => Longer(Shown(Units + "Bytes", "1,023"), Shown(Units + "SizeKB", "999.9"));

    private string? Duration() => Shown(Units + "DurationMinS", "59", "59");

    /// <summary>A word that people type to confirm has another such word as its example, and each of them can stand there.</summary>
    private string? TypedWord(SourceMessage message, Placeholder placeholder)
    {
        var words = set.CatalogsOf(message.Catalog.Component).SelectMany(c => c.Messages).Where(m => m.Role == "typedWord").ToList();
        return words.Any(w => w.Variants.Any(v => v.Text.Raw == placeholder.Example)) ? words.Select(w => Text(w).Raw).MaxBy(w => w.Length) : null;
    }

    private string? Key(Placeholder placeholder, Use use)
    {
        if (placeholder.Chords.Count == 0)
        {
            var keys = _own.Keys.Union(_english.Keys).Except(KeyNameTables.Modifiers);
            return Joined([.. ThreeModifiers, keys.MaxBy(k => Name(k, use).Length) ?? ""], use);
        }
        var chords = placeholder.Chords.Select(c => (string?)Chord(c, use)).ToList();
        if (chords.Count == 2) return Shown(Lists + "ListOrTwo", chords[0], chords[1]);
        int last = chords.Count - 1;
        string? list = chords[last];
        for (int i = last - 1; i >= 0; i--) list = Shown(Lists + (i == last - 1 ? "ListOrEnd" : i == 0 ? "ListOrStart" : "ListOrMiddle"), chords[i], list);
        return list;
    }

    private string Chord(string chord, Use use) => Joined(chord.Split('+'), use);

    private string Joined(IEnumerable<string> keys, Use use) => string.Join('+', keys.Select(k => Name(k, use)));

    /// <summary>The longest name that the product's <c>KeyNameTable</c> gives a key on one of the three systems.</summary>
    private string Name(string key, Use use)
    {
        var (own, english) = (_own.GetValueOrDefault(key), _english.GetValueOrDefault(key));
        return Enumerable.Range(0, 3).Select(On).MaxBy(n => n.Length)!;

        string On(int system)
        {
            string? shown = Shown(own), inEnglish = Shown(english);
            return use switch
            {
                Use.Terminal => own?.Terminal ?? english?.Terminal ?? inEnglish,
                Use.Spoken => Spoken(own) ?? (shown?.All(c => char.IsLetterOrDigit(c) || c == ' ') == true ? shown : Spoken(english)) ?? shown ?? inEnglish,
                _ => shown ?? inEnglish,
            } ?? key;

            string? Shown(KeyNameEntry? entry) => (system switch { 0 => entry?.Windows, 1 => entry?.Linux, _ => entry?.MacOS }) ?? entry?.Name;
            string? Spoken(KeyNameEntry? entry) => (system == 2 ? entry?.SpokenMacOS : null) ?? entry?.Spoken;
        }
    }

    private static Use UseIn(SourceMessage message) =>
        SpokenRoles.Contains(message.Role) ? Use.Spoken : message.Catalog.Component == "FileCat.Terminal" ? Use.Terminal : Use.Display;

    /// <summary>A text of <c>FileCat.Core</c> with values in the places of its placeholders, from left to right.</summary>
    private string? Shown(string id, params string?[] values)
    {
        if (values.Contains(null) || set.Find(id) is not { Variants.Count: > 0 } message) return null;
        var shown = new StringBuilder();
        int next = 0;
        foreach (var part in Text(message).Parts) shown.Append(part.Kind == PartKind.Placeholder && next < values.Length ? values[next++] : part.Value);
        return shown.ToString();
    }

    /// <summary>The language's text of a message; the form for a large number, when it has several.</summary>
    private MessageText Text(SourceMessage message)
    {
        const string other = "other";
        var (member, category) = (message.Select?.Members[0], message.Plural is null ? null : other);
        return translations?.Invoke(message, member, category, null)?.Text ?? message.Text(member, category, null);
    }

    private static string? Longer(string? one, string? another) => one is null || another is null ? null : one.Length >= another.Length ? one : another;

    private static string Filled(string head, string tail, int units) =>
        units < head.Length + tail.Length ? new string('m', units) : head + new string('m', units - head.Length - tail.Length) + tail;
}
