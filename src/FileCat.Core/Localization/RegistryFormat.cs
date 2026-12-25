// l10n-file: technical (the localization runtime itself: these texts go to the log and stay English)
namespace FileCat.Core.Localization;

/// <summary>How far a language's texts have come. A language of the state <see cref="Test"/> is in no release.</summary>
public enum LanguageState { Source, Preview, Reviewed, Test }

/// <summary>The names of one key or modifier; a name that its table does not give is null.</summary>
/// <param name="Key">The canonical name, as <c>KeyChord</c> holds it, or "Ctrl", "Alt", "Shift" or "Meta".</param>
internal sealed record KeyNameEntry(string Key, string Name)
{
    public string? Windows { get; init; }
    public string? Linux { get; init; }
    public string? MacOS { get; init; }
    public string? Terminal { get; init; }
    public string? Spoken { get; init; }
    public string? SpokenMacOS { get; init; }
}

/// <summary>One language of the registry; <c>CATALOG_FORMAT.md</c> §7.1 says what each member means.</summary>
internal sealed record RegistryEntry
{
    private static readonly (char, char)[] NoTwins = new (char, char)[0]; // see the remarks of RegistryFormat

    public required string Id { get; init; }
    public string Name { get; init; } = "";
    public string Endonym { get; init; } = "";
    public string Script { get; init; } = "";
    public bool RightToLeft { get; init; }
    public LanguageState State { get; init; }
    public bool Enabled { get; init; }
    public bool HanSpacing { get; init; }
    public bool ApostropheBreaks { get; init; }
    public bool LatinAccessKeys { get; init; }
    public IReadOnlyList<string> Match { get; init; } = [];
    public IReadOnlyList<string> Exclude { get; init; } = [];
    public string TypedLetters { get; init; } = "";
    public IReadOnlyList<string> Abbreviations { get; init; } = [];

    /// <summary>Empty when the list gives none, as is <see cref="Sample"/>.</summary>
    public string Windows { get; init; } = "";

    public string Sample { get; init; } = "";
    public IReadOnlyList<string> Reviewers { get; init; } = [];

    /// <summary>The categories that whole numbers reach, in CLDR's order.</summary>
    public PluralCategory[] Categories { get; init; } = [PluralCategory.Other];

    public PluralRule Plural { get; init; } = new([]);
    public IReadOnlyList<KeyNameEntry> KeyNames { get; init; } = [];
    public (char Typed, char Latin)[] LayoutTwins { get; init; } = NoTwins;
}

/// <summary>
/// The language registry, a resource of <c>FileCat.Core</c> (<c>docs/design/localization/CATALOG_FORMAT.md</c> §10.1). The
/// localization tool, which writes it, compiles this file too, so it uses nothing outside the base class library.
/// </summary>
/// <remarks>
/// Every start reads the registry, and the first use of a type or of a method costs more than the reading. The reader has
/// arrays and loops instead of lists and searches for that reason, and no empty list of a value type: the runtime would have to
/// compile that one's code.
/// </remarks>
internal static class RegistryFormat
{
    public const string ResourceName = "FileCat.Languages";
    public const int Version = 1;
    public const int HeaderLength = 12;
    public const int LargestResource = 65_536;
    public const int MostLanguages = 64;
    public const string SourceLanguage = "en";

    // The bits of a language's first byte of flags; the state stands in the two bits after the first.
    public const int RightToLeftBit = 1;
    public const int StateShift = 1;
    public const int EnabledBit = 8;

    // The bits of its text options.
    public const int HanSpacingBit = 1;
    public const int ApostropheBreaksBit = 2;
    public const int LatinAccessKeysBit = 4;

    private const int LongestId = 24;
    private const int ScriptLength = 4;

    public static ReadOnlySpan<byte> Magic => "FCLG"u8;

    /// <summary>The languages in the registry's order, or null when one of the checks of §10.1 fails. It never throws.</summary>
    public static RegistryEntry[]? Read(ReadOnlySpan<byte> resource, out string? problem)
    {
        problem = Read(resource, out RegistryEntry[] entries);
        return problem is null ? entries : null;
    }

    public static bool IsId(string id)
    {
        foreach (char c in id)
            if (!char.IsAsciiLetterOrDigit(c) && c != '-') return false;
        return id.Length is >= 2 and <= LongestId;
    }

    private static string? Read(ReadOnlySpan<byte> resource, out RegistryEntry[] entries)
    {
        entries = [];
        if (!resource.StartsWith(Magic)) return "it is no language registry";
        if (resource.Length is < HeaderLength or > LargestResource) return $"it has {resource.Length} bytes";
        var reader = new ByteReader(resource, Magic.Length, resource.Length);
        int version = reader.UInt16(), count = reader.UInt16(), length = reader.Int32();
        if (version != Version) return $"its format has the version {version}, not {Version}";
        if (length != resource.Length) return $"it has {resource.Length} bytes, not {length}";
        if (count is 0 or > MostLanguages) return $"it has {count} languages";

        entries = new RegistryEntry[count];
        var parts = new Parts[count];
        string source = "";
        int sources = 0;
        for (int i = 0; i < count; i++)
        {
            entries[i] = ReadLanguage(ref reader, out parts[i]);
            if (reader.Failed) return $"language {i} is cut off";
            if (!IsId(entries[i].Id)) return $"language {i} has no valid ID";
            if (entries[i].State == LanguageState.Source) (source, sources) = (entries[i].Id, sources + 1);
        }
        if (sources != 1 || source != SourceLanguage) return $"{SourceLanguage} is not its one source language";

        // The parts follow each other in this order, so each ends where the next one begins, and none after the resource does.
        int start = reader.Position, twinsStart = length;
        foreach (var part in parts)
            if (part.LayoutTwins != 0) twinsStart = Math.Min(twinsStart, part.LayoutTwins);
        int keyNamesStart = twinsStart;
        foreach (var part in parts)
            if (part.KeyNames != 0) keyNamesStart = Math.Min(keyNamesStart, part.KeyNames);
        for (int i = 0; i < count; i++)
        {
            // Languages with the same rule or the same names have one part for all of them.
            int sameRule = i, sameNames = i;
            for (int before = i - 1; before >= 0; before--)
            {
                if (parts[before].Plural == parts[i].Plural) sameRule = before;
                if (parts[before].KeyNames == parts[i].KeyNames) sameNames = before;
            }
            var (plural, keyNames, layoutTwins) = (entries[sameRule].Plural, entries[sameNames].KeyNames, entries[i].LayoutTwins);
            if (parts[i].Plural != 0 && sameRule == i)
            {
                if (!TryAt(resource, parts[i].Plural, start, keyNamesStart, out var part)) return Outside(i, "plural rule");
                plural = ReadRule(ref part);
                if (part.Failed) return Outside(i, "plural rule");
            }
            if (parts[i].KeyNames != 0 && sameNames == i)
            {
                if (!TryAt(resource, parts[i].KeyNames, start, twinsStart, out var part)) return Outside(i, "key-name table");
                keyNames = ReadKeyNames(ref part);
                if (part.Failed) return Outside(i, "key-name table");
            }
            if (parts[i].LayoutTwins != 0)
            {
                if (!TryAt(resource, parts[i].LayoutTwins, start, resource.Length, out var part)) return Outside(i, "layout twins");
                layoutTwins = ReadTwins(ref part);
                if (part.Failed) return Outside(i, "layout twins");
            }
            entries[i] = entries[i] with { Plural = plural, KeyNames = keyNames, LayoutTwins = layoutTwins };
        }
        return null;
    }

    private static string Outside(int language, string part) => $"the {part} of language {language} lies outside its part";

    private static bool TryAt(ReadOnlySpan<byte> resource, int offset, int start, int end, out ByteReader reader)
    {
        bool isInside = offset >= start && offset < end;
        reader = isInside ? new ByteReader(resource, offset, end) : default;
        return isInside;
    }

    private static RegistryEntry ReadLanguage(ref ByteReader reader, out Parts parts)
    {
        string id = reader.Text(), name = reader.Text(), endonym = reader.Text(), script = reader.Text(ScriptLength);
        int flags = reader.Byte(), options = reader.Byte();
        var entry = new RegistryEntry
        {
            Id = id,
            Name = name,
            Endonym = endonym,
            Script = script,
            RightToLeft = (flags & RightToLeftBit) != 0,
            State = (LanguageState)((flags >> StateShift) & 3),
            Enabled = (flags & EnabledBit) != 0,
            HanSpacing = (options & HanSpacingBit) != 0,
            ApostropheBreaks = (options & ApostropheBreaksBit) != 0,
            LatinAccessKeys = (options & LatinAccessKeysBit) != 0,
            Match = reader.Texts(),
            Exclude = reader.Texts(),
            TypedLetters = reader.Text(),
            Abbreviations = reader.Texts(),
            Windows = reader.Text(),
            Sample = reader.Text(),
            Reviewers = reader.Texts(),
            Categories = ReadCategories(ref reader),
        };
        parts = new Parts(reader.Int32(), reader.Int32(), reader.Int32());
        return entry;
    }

    private static PluralCategory[] ReadCategories(ref ByteReader reader)
    {
        var categories = new PluralCategory[reader.Byte()];
        for (int i = 0; i < categories.Length; i++) categories[i] = ReadCategory(ref reader);
        return categories;
    }

    private static PluralCategory ReadCategory(ref ByteReader reader)
    {
        var category = (PluralCategory)reader.Byte();
        if (category > PluralCategory.Other) reader.Failed = true;
        return category;
    }

    private static PluralRule ReadRule(ref ByteReader reader)
    {
        var conditions = new PluralCondition[reader.Byte()];
        for (int i = 0; i < conditions.Length && !reader.Failed; i++)
        {
            var category = ReadCategory(ref reader);
            var alternatives = new PluralRelation[reader.Byte()][];
            for (int j = 0; j < alternatives.Length; j++)
            {
                alternatives[j] = new PluralRelation[reader.Byte()];
                for (int k = 0; k < alternatives[j].Length; k++) alternatives[j][k] = ReadRelation(ref reader);
            }
            conditions[i] = new PluralCondition(category, alternatives);
        }
        return new PluralRule(conditions);
    }

    private static PluralRelation ReadRelation(ref ByteReader reader)
    {
        var operand = (PluralOperand)reader.Byte();
        if (operand > PluralOperand.E) reader.Failed = true;
        uint modulus = (uint)reader.Int32();
        bool isNegated = reader.Byte() != 0;
        var ranges = new (uint, uint)[reader.Byte()];
        for (int i = 0; i < ranges.Length; i++) ranges[i] = ((uint)reader.Int32(), (uint)reader.Int32());
        return new PluralRelation(operand, modulus, isNegated, ranges);
    }

    private static KeyNameEntry[] ReadKeyNames(ref ByteReader reader)
    {
        var entries = new KeyNameEntry[reader.UInt16()];
        for (int i = 0; i < entries.Length && !reader.Failed; i++)
        {
            string key = reader.Text(), name = reader.Text();
            int given = reader.Byte();
            entries[i] = new KeyNameEntry(key, name)
            {
                Windows = Next(ref reader, given, 0),
                Linux = Next(ref reader, given, 1),
                MacOS = Next(ref reader, given, 2),
                Terminal = Next(ref reader, given, 3),
                Spoken = Next(ref reader, given, 4),
                SpokenMacOS = Next(ref reader, given, 5),
            };
        }
        return entries;

        static string? Next(ref ByteReader reader, int given, int bit) => (given >> bit & 1) != 0 ? reader.Text() : null;
    }

    private static (char, char)[] ReadTwins(ref ByteReader reader)
    {
        var twins = new (char, char)[reader.UInt16()];
        for (int i = 0; i < twins.Length && !reader.Failed; i++) twins[i] = ((char)reader.UInt16(), (char)reader.UInt16());
        return twins;
    }

    /// <summary>Where a language's parts begin; 0 for one that it does not have.</summary>
    private sealed record Parts(int Plural, int KeyNames, int LayoutTwins);
}
