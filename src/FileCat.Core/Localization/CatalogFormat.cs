// l10n-file: technical (the localization runtime itself: these texts go to the log and stay English)
using System.Buffers.Binary;
using System.Text;

namespace FileCat.Core.Localization;

/// <summary>
/// The numbers of a compiled catalog (<c>docs/design/localization/CATALOG_FORMAT.md</c> §10). The localization tool, which
/// writes the catalogs, compiles this file too, so it uses nothing outside the base class library.
/// </summary>
internal static class CatalogFormat
{
    /// <summary>What a catalog's manifest resource is called before the language's ID.</summary>
    public const string ResourcePrefix = "FileCat.Catalog.";

    public const int Version = 1;
    public const int ShapeHashLength = 32;

    /// <summary>The bytes before the language's ID: the magic, the version, the flags, the shape hash, the two counts and the ID's length.</summary>
    public const int HeaderLength = 50;

    public const int LargestCatalog = 64 << 20;
    public const int LargestText = 64 << 10;
    public const int MostPlaceholders = 16;

    /// <summary>What a name, a path and any other value from outside FileCat are shortened to where a message says nothing else.</summary>
    public const int LongestName = 80;
    public const int LongestPath = 160;
    public const int LongestText = 256;

    public static ReadOnlySpan<byte> Magic => "FCAT"u8;
}

[Flags]
internal enum CatalogFlags : ushort { None = 0, RightToLeft = 1, Reviewed = 2, Test = 4 }

/// <summary>How far the translation in a slot has come. A missing one holds the English text.</summary>
internal enum SlotState : byte { Reviewed, Draft, NeedsReview, Missing }

[Flags]
internal enum MessageFlags : byte
{
    None = 0,

    /// <summary>The text names two things in the order of their places on the screen.</summary>
    Sides = 1,

    /// <summary>The text is English in every language.</summary>
    English = 2,

    /// <summary>The text is spoken, not drawn, so a key in it has its spoken name.</summary>
    Spoken = 4,

    /// <summary>An underscore in the text marks an access key.</summary>
    Mnemonics = 8,

    /// <summary>The text is a row of keys and their labels, whose places from the left are the same in every language.</summary>
    Keys = 16,

    /// <summary>A person has to read the whole text before acting: a question, the text of a dialog, a safety text.</summary>
    ReadBeforeActing = 32,

    /// <summary>The text becomes a name, or it is compared with what a person types, so it never holds a direction mark.</summary>
    Unmarked = 64,
}

/// <summary>The placeholder types of <c>CATALOG_FORMAT.md</c> §5.2. The values are the type codes of its §10.2.</summary>
internal enum PlaceholderKind : byte
{
    Name, Path, Text, Code, Msg, Count, Number, Ordinal, Size, Rate, Percent, Duration, TimeLeft, Date, Time, DateTime, Key, Command, Enum,
}

/// <summary>What catalogs and stored texts call a placeholder type, and the values of its option <c>style</c>.</summary>
internal sealed record PlaceholderType(PlaceholderKind Kind, string Name, params string[] Styles)
{
    // One C# enum serves the three types that show a point in time.
    private static readonly string[] DateStyles = ["regional", "regionalMinutes", "column", "columnSeconds", "columnMinutes"];

    // The styles that are a Boolean in C#, in the order of their bits.
    private static readonly string[] Switches = ["quoted", "invariant", "average", "decimal1"];

    /// <summary>In the order of the types' codes.</summary>
    public static IReadOnlyList<PlaceholderType> All { get; } =
    [
        new(PlaceholderKind.Name, "name"),
        new(PlaceholderKind.Path, "path", "quoted"),
        new(PlaceholderKind.Text, "text"),
        new(PlaceholderKind.Code, "code"),
        new(PlaceholderKind.Msg, "msg"),
        new(PlaceholderKind.Count, "count", "invariant"),
        new(PlaceholderKind.Number, "number", "integer", "decimal1", "decimal2", "fixed1", "fixed2", "plain", "twoDigits", "hex", "invariant"),
        new(PlaceholderKind.Ordinal, "ordinal"),
        new(PlaceholderKind.Size, "size", "unit", "compact", "exact", "binary", "binaryWhole"),
        new(PlaceholderKind.Rate, "rate", "average"),
        new(PlaceholderKind.Percent, "percent", "decimal1"),
        new(PlaceholderKind.Duration, "duration", "default", "padded", "long"),
        new(PlaceholderKind.TimeLeft, "timeLeft"),
        new(PlaceholderKind.Date, "date", "regional", "column"),
        new(PlaceholderKind.Time, "time", "regional", "regionalMinutes"),
        new(PlaceholderKind.DateTime, "dateTime", DateStyles),
        new(PlaceholderKind.Key, "key"),
        new(PlaceholderKind.Command, "command"),
        new(PlaceholderKind.Enum, "enum"),
    ];

    public static PlaceholderType Of(PlaceholderKind kind) => All[(int)kind];

    public static PlaceholderType? Find(string? name) => All.FirstOrDefault(t => t.Name == name);

    /// <summary>What a value is shortened to where its message says nothing else; 0 for a type that is never shortened.</summary>
    public int Max => Kind switch
    {
        PlaceholderKind.Name => CatalogFormat.LongestName,
        PlaceholderKind.Path => CatalogFormat.LongestPath,
        PlaceholderKind.Text => CatalogFormat.LongestText,
        _ => 0,
    };

    /// <summary>The type has one style, which is set or not. The others have an enum, whose first member is the default.</summary>
    public bool HasSwitch => Styles.Length == 1;

    /// <summary>The number that stands for a style in a descriptor: its place in the enum, or its bit.</summary>
    public byte StyleCode(string style) => (byte)(HasSwitch ? 1 << Array.IndexOf(Switches, style) : Array.IndexOf(Members, style));

    /// <summary>The style that a number stands for; null for the default, which has the number 0.</summary>
    public string? StyleName(byte code) => code == 0 ? null : Styles.FirstOrDefault(s => StyleCode(s) == code);

    private string[] Members => Kind is PlaceholderKind.Date or PlaceholderKind.Time ? DateStyles : Styles;
}

/// <summary>
/// What a component's index says about one message in four bytes, which no language changes. A slot is one text: the
/// message's text for one selector member, one plural category and one width step.
/// </summary>
/// <param name="Members">The number of selector members, or 1.</param>
/// <param name="Steps">The number of width steps, or 1.</param>
internal readonly record struct MessageLayout(int Members, bool IsPlural, int Steps, MessageFlags Flags)
{
    public const int Length = 4;

    public static MessageLayout At(ReadOnlySpan<byte> layouts, int message)
    {
        var bytes = layouts.Slice(message * Length, Length);
        return new MessageLayout(bytes[0], bytes[1] != 0, bytes[2], (MessageFlags)bytes[3]);
    }

    public byte[] ToBytes() => [checked((byte)Members), IsPlural ? (byte)1 : (byte)0, checked((byte)Steps), (byte)Flags];

    /// <param name="categories">The number of the language's plural categories.</param>
    public int Slots(int categories) => Members * (IsPlural ? categories : 1) * Steps;

    /// <summary>A text's slot, counted from the message's first one.</summary>
    /// <param name="category">The position in the language's list of plural categories; 0 for a message that is not plural.</param>
    public int Slot(int member, int category, int step, int categories) => (member * (IsPlural ? categories : 1) + category) * Steps + step;
}

internal enum CompiledPartKind { Literal, Placeholder, LeftToRight, RightToLeft, Key }

/// <param name="Text">The literal, or a directive's content.</param>
/// <param name="Position">A placeholder's position in the message's <c>args</c>.</param>
internal sealed record CompiledPart(CompiledPartKind Kind, string Text, int Position);

/// <summary>
/// The marks in a compiled text. Rule V-07 keeps these characters out of every catalog, so in a sound text each of them is
/// one that the compiler wrote.
/// </summary>
internal static class CompiledText
{
    /// <summary>Begins a placeholder. The next character is <see cref="FirstPosition"/> plus the placeholder's position.</summary>
    public const char Placeholder = (char)0xE000;
    public const char FirstPosition = (char)0xE100;

    /// <summary>The marks around a key that a text writes out, <c>{key:…}</c>.</summary>
    public const char Key = (char)0xE001;
    public const char EndOfKey = (char)0xE002;

    /// <summary>The isolates around <c>{ltr:…}</c> and <c>{rtl:…}</c>.</summary>
    public const char LeftToRight = (char)0x2066;
    public const char RightToLeft = (char)0x2067;
    public const char EndOfIsolate = (char)0x2069;

    private const char LastPrivateUse = (char)0xF8FF;

    /// <summary>Splits a compiled text. A damaged one loses the marks that make no whole form and keeps its words.</summary>
    public static CompiledPart[] Parse(string text)
    {
        if (NextMark(text, 0) < text.Length) return Split(text);
        return text.Length == 0 ? [] : [new CompiledPart(CompiledPartKind.Literal, text, 0)];
    }

    private static CompiledPart[] Split(string text)
    {
        var parts = new List<CompiledPart>();
        int literal = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char mark = text[i];
            if (!IsMark(mark)) continue;
            AddLiteral(i);
            if (mark == Placeholder)
            {
                if (i + 1 < text.Length && text[i + 1] is >= FirstPosition and <= LastPrivateUse)
                    parts.Add(new CompiledPart(CompiledPartKind.Placeholder, "", text[++i] - FirstPosition));
            }
            else if (mark is LeftToRight or RightToLeft or Key)
            {
                int end = NextMark(text, i + 1);
                if (end < text.Length && text[end] == (mark == Key ? EndOfKey : EndOfIsolate))
                {
                    var kind = mark == Key ? CompiledPartKind.Key : mark == LeftToRight ? CompiledPartKind.LeftToRight : CompiledPartKind.RightToLeft;
                    parts.Add(new CompiledPart(kind, text[(i + 1)..end], 0));
                    i = end;
                }
            }
            literal = i + 1;
        }
        AddLiteral(text.Length);
        return [.. parts];

        void AddLiteral(int end)
        {
            if (end > literal) parts.Add(new CompiledPart(CompiledPartKind.Literal, text[literal..end], 0));
        }
    }

    private static int NextMark(string text, int from)
    {
        while (from < text.Length && !IsMark(text[from])) from++;
        return from;
    }

    private static bool IsMark(char c) => c is >= LeftToRight and <= EndOfIsolate or >= Placeholder and <= EndOfKey;
}

/// <summary>
/// Reads the encoding of the language registry and of the descriptors (<c>CATALOG_FORMAT.md</c> §10.1) one value after another:
/// little-endian numbers, texts with two bytes of length and lists with one byte of count. Past the end it has failed and gives
/// zeros and empty texts.
/// </summary>
internal ref struct ByteReader(ReadOnlySpan<byte> bytes, int position, int end)
{
    private readonly ReadOnlySpan<byte> _bytes = bytes;

    public int Position { get; private set; } = position;
    public bool Failed { get; set; }

    public int Byte() => Raw(1) is [var value] ? value : 0;

    public int UInt16() => Raw(2) is { Length: 2 } value ? BinaryPrimitives.ReadUInt16LittleEndian(value) : 0;

    public int Int32() => Raw(4) is { Length: 4 } value ? BinaryPrimitives.ReadInt32LittleEndian(value) : 0;

    public string Text() => Text(UInt16());

    public string Text(int length) => Encoding.UTF8.GetString(Raw(length));

    public string[] Texts()
    {
        var texts = new string[Byte()];
        for (int i = 0; i < texts.Length; i++) texts[i] = Text();
        return texts;
    }

    /// <summary>Empty when fewer bytes are left.</summary>
    public ReadOnlySpan<byte> Raw(int length)
    {
        Failed |= length > end - Position;
        if (Failed) return default;
        Position += length;
        return _bytes.Slice(Position - length, length);
    }
}
