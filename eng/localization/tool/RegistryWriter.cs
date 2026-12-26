using System.Text;

namespace FileCat.Localization.Tool;

/// <summary>Writes the language registry, a resource of <c>FileCat.Core</c> (<c>CATALOG_FORMAT.md</c> §10.1).</summary>
internal static class RegistryWriter
{
    private const int LengthOffset = 8;
    private const int ScriptLength = 4;

    /// <summary>A language as the registry holds it.</summary>
    public static RegistryEntry Entry(Language language, CldrPlurals plurals, KeyNameTables keyNames) => new()
    {
        Id = language.Id,
        Name = language.Name,
        Endonym = language.Endonym,
        Script = language.Script,
        RightToLeft = language.RightToLeft,
        State = language.State,
        Enabled = language.Enabled,
        HanSpacing = language.HanSpacing,
        ApostropheBreaks = language.ApostropheBreaks,
        LatinAccessKeys = language.LatinAccessKeys,
        Match = language.Match,
        Exclude = language.Exclude,
        TypedLetters = language.TypedLetters,
        Abbreviations = language.Abbreviations,
        Windows = language.Windows ?? "",
        Sample = language.Sample,
        Reviewers = language.Reviewers,
        Categories = [.. language.Plural.Select(c => Enum.Parse<PluralCategory>(c, ignoreCase: true))],
        Plural = CldrPlurals.Compile(plurals.Rules(language.PluralRule)!),
        KeyNames = keyNames.Find(language.KeyNames)!,
        LayoutTwins = [.. language.LayoutTwins.SelectMany(WithCapitals)],
    };

    public static byte[] Write(IReadOnlyList<RegistryEntry> entries)
    {
        var registry = new ByteWriter();
        registry.Raw(RegistryFormat.Magic);
        registry.UInt16(RegistryFormat.Version);
        registry.UInt16(entries.Count);
        registry.Int32(0);
        var offsets = entries.Select(e => WriteLanguage(registry, e)).ToList();

        WriteParts(offsets.Zip(entries, (at, e) => (at.Plural, Rule(e.Plural))));
        WriteParts(offsets.Zip(entries, (at, e) => (at.KeyNames, KeyNames(e.KeyNames))));
        foreach (var (at, entry) in offsets.Zip(entries))
            if (entry.LayoutTwins.Length > 0) WriteParts([(at.LayoutTwins, Twins(entry.LayoutTwins))]);
        registry.SetInt32(LengthOffset, registry.Length);
        return registry.ToArray();

        // Languages with the same rule or the same names share one part.
        void WriteParts(IEnumerable<(int OffsetAt, byte[] Part)> parts)
        {
            var written = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var (at, part) in parts)
            {
                string content = Convert.ToHexString(part);
                if (!written.TryGetValue(content, out int offset))
                {
                    written.Add(content, offset = registry.Length);
                    registry.Raw(part);
                }
                registry.SetInt32(at, offset);
            }
        }
    }

    /// <summary>Returns where the offsets of the language's three parts stand.</summary>
    private static (int Plural, int KeyNames, int LayoutTwins) WriteLanguage(ByteWriter registry, RegistryEntry entry)
    {
        registry.Text(entry.Id);
        registry.Text(entry.Name);
        registry.Text(entry.Endonym);
        registry.Raw(Encoding.ASCII.GetBytes(entry.Script.PadRight(ScriptLength)));
        registry.Byte((entry.RightToLeft ? RegistryFormat.RightToLeftBit : 0) | ((int)entry.State << RegistryFormat.StateShift)
            | (entry.Enabled ? RegistryFormat.EnabledBit : 0));
        registry.Byte((entry.HanSpacing ? RegistryFormat.HanSpacingBit : 0) | (entry.ApostropheBreaks ? RegistryFormat.ApostropheBreaksBit : 0)
            | (entry.LatinAccessKeys ? RegistryFormat.LatinAccessKeysBit : 0));
        registry.List(entry.Match, registry.Text);
        registry.List(entry.Exclude, registry.Text);
        registry.Text(entry.TypedLetters);
        registry.List(entry.Abbreviations, registry.Text);
        registry.Text(entry.Windows);
        registry.Text(entry.Sample);
        registry.List(entry.Reviewers, registry.Text);
        registry.List(entry.Categories, c => registry.Byte((int)c));
        int offsets = registry.Length;
        for (int part = 0; part < 3; part++) registry.Int32(0);
        return (offsets, offsets + sizeof(int), offsets + 2 * sizeof(int));
    }

    private static byte[] Rule(PluralRule rule)
    {
        var part = new ByteWriter();
        part.List(rule.Conditions, condition =>
        {
            part.Byte((int)condition.Category);
            part.List(condition.Alternatives, relations => part.List(relations, relation =>
            {
                part.Byte((int)relation.Operand);
                part.Int32((int)relation.Modulus);
                part.Byte(relation.IsNegated ? 1 : 0);
                part.List(relation.Ranges, range =>
                {
                    part.Int32((int)range.Low);
                    part.Int32((int)range.High);
                });
            }));
        });
        return part.ToArray();
    }

    private static byte[] KeyNames(IReadOnlyList<KeyNameEntry> names)
    {
        var part = new ByteWriter();
        part.UInt16(names.Count);
        foreach (var name in names)
        {
            string?[] others = [name.Windows, name.Linux, name.MacOS, name.Terminal, name.Spoken, name.SpokenMacOS];
            part.Text(name.Key);
            part.Text(name.Name);
            part.Byte(others.Index().Sum(o => o.Item is null ? 0 : 1 << o.Index));
            foreach (string other in others.OfType<string>()) part.Text(other);
        }
        return part.ToArray();
    }

    private static byte[] Twins(IReadOnlyList<(char Typed, char Latin)> twins)
    {
        var part = new ByteWriter();
        part.UInt16(twins.Count);
        foreach (var (typed, latin) in twins)
        {
            part.UInt16(typed);
            part.UInt16(latin);
        }
        return part.ToArray();
    }

    // The registration list has the pairs in lower case; a letter without a capital has one pair alone.
    private static IEnumerable<(char Typed, char Latin)> WithCapitals(KeyValuePair<char, char> pair)
    {
        yield return (pair.Key, pair.Value);
        if (char.ToUpperInvariant(pair.Key) is var capital && capital != pair.Key) yield return (capital, char.ToUpperInvariant(pair.Value));
    }
}
