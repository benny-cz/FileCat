using FileCat.Core.Commands;

namespace FileCat.Core.Localization;

/// <summary>
/// The value of one placeholder, with the type and the options that its catalog entry declares, so that the formatter needs
/// nothing else. The generated accessors make these values; <see cref="LocalizedText.Of(MessageArg)"/> makes a text of one.
/// </summary>
public readonly struct MessageArg : IEquatable<MessageArg>
{
    // One more than the type's code, so that an empty value is None and not a name.
    private readonly byte _kind;

    // A number, a double's bits, a time's or a duration's ticks or a path's syntax. Everything else is an object.
    private readonly long _bits;
    private readonly object? _object;

    private MessageArg(PlaceholderKind kind, object? value = null, long bits = 0) => (_kind, _object, _bits) = ((byte)(kind + 1), value, bits);

    /// <summary>The place of the selector, whose value has chosen the text and never stands in it.</summary>
    public static readonly MessageArg None;

    internal bool IsNone => _kind == 0;
    internal PlaceholderKind Kind => (PlaceholderKind)(_kind - 1);

    /// <summary>The units that a name, a path or a text is shortened to.</summary>
    internal int Max { get; private init; }

    /// <summary>The number of the option <c>style</c> (<see cref="PlaceholderType.StyleCode"/>).</summary>
    internal byte Style { get; private init; }

    /// <summary>A number with a fraction, which <see cref="Double"/> holds and <see cref="Integer"/> does not.</summary>
    internal bool IsDouble { get; private init; }

    /// <summary>The time is in UTC, not in local time.</summary>
    internal bool IsUtc { get; private init; }

    internal long Integer => _bits;
    internal double Double => IsDouble ? BitConverter.Int64BitsToDouble(_bits) : _bits;
    internal TimeSpan Span => new(_bits);
    internal DateTime Moment => new(_bits, IsUtc ? DateTimeKind.Utc : DateTimeKind.Unspecified);
    internal TimeEstimate Estimate => _object is TimeEstimate estimate ? estimate : default;
    internal PathValue PathValue => new(String, (PathSyntax)_bits);
    internal string? String => _object as string;
    internal LocalizedText? Message => _object as LocalizedText;
    internal KeyChord[]? Chords => _object as KeyChord[];

    /// <summary>The name of a file, a folder or an archive's member.</summary>
    public static MessageArg Name(string? value, int max = CatalogFormat.LongestName) => new(PlaceholderKind.Name, value) { Max = max };

    /// <param name="quoted">Whole and between quotation marks, as JSON writes it; for a report that programs read too.</param>
    public static MessageArg Path(PathValue value, int max = CatalogFormat.LongestPath, bool quoted = false) =>
        new(PlaceholderKind.Path, value.Text, (long)value.Syntax) { Max = max, Style = Switch(PlaceholderKind.Path, quoted) };

    /// <summary>Any other text from outside FileCat: a volume's label, a server's reply.</summary>
    public static MessageArg Text(string? value, int max = CatalogFormat.LongestText) => new(PlaceholderKind.Text, value) { Max = max };

    /// <summary>A text that programs read: an option, an identifier, an error's name.</summary>
    public static MessageArg Code(string? value) => new(PlaceholderKind.Code, value);

    /// <summary>A text of FileCat's own that stands in another one.</summary>
    public static MessageArg Msg(LocalizedText? value) => new(PlaceholderKind.Msg, value);

    /// <summary>A number of things.</summary>
    /// <param name="invariant">Grouped as in English, whatever the regional format is; for a report's tables.</param>
    public static MessageArg Count(long value, bool invariant = false) => new(PlaceholderKind.Count, bits: value) { Style = Switch(PlaceholderKind.Count, invariant) };

    /// <summary>A number that counts nothing: a position, an error's code, a version's part.</summary>
    public static MessageArg Number(long value, NumberStyle style = NumberStyle.Integer) => new(PlaceholderKind.Number, bits: value) { Style = (byte)style };

    public static MessageArg Number(double value, NumberStyle style) => Fraction(PlaceholderKind.Number, value, (byte)style);

    /// <summary>A number that names a place in an order. It is written as a number, never as "1st".</summary>
    public static MessageArg Ordinal(long value) => new(PlaceholderKind.Ordinal, bits: value);

    /// <param name="fraction">1 for the whole.</param>
    public static MessageArg Percent(double fraction, bool decimal1 = false) => Fraction(PlaceholderKind.Percent, fraction, Switch(PlaceholderKind.Percent, decimal1));

    /// <summary>A number of bytes with its unit. A negative one is not known.</summary>
    public static MessageArg Size(long bytes, SizeStyle style = SizeStyle.Unit) => new(PlaceholderKind.Size, bits: bytes) { Style = (byte)style };

    /// <param name="average">Measured over a whole job, so that a low rate is worth a decimal.</param>
    public static MessageArg Rate(double bytesPerSecond, bool average = false) => Fraction(PlaceholderKind.Rate, bytesPerSecond, Switch(PlaceholderKind.Rate, average));

    public static MessageArg Duration(TimeSpan value, DurationStyle style = DurationStyle.Default) => new(PlaceholderKind.Duration, bits: value.Ticks) { Style = (byte)style };

    /// <summary>The time that a job still needs, as a phrase ("about 2 min").</summary>
    public static MessageArg TimeLeft(TimeEstimate value) => new(PlaceholderKind.TimeLeft, value);

    public static MessageArg DateAndTime(DateTime local, DateStyle style = DateStyle.Regional) => Time(PlaceholderKind.DateTime, local, style);

    /// <param name="style"><see cref="DateStyle.Regional"/> or <see cref="DateStyle.Column"/>.</param>
    public static MessageArg Date(DateTime local, DateStyle style = DateStyle.Regional) => Time(PlaceholderKind.Date, local, style);

    /// <param name="style"><see cref="DateStyle.Regional"/> or <see cref="DateStyle.RegionalMinutes"/>.</param>
    public static MessageArg Time(DateTime local, DateStyle style = DateStyle.Regional) => Time(PlaceholderKind.Time, local, style);

    public static MessageArg Key(KeyChord chord) => new(PlaceholderKind.Key, new[] { chord });

    /// <summary>Keys that do the same. The text says "or" between them.</summary>
    public static MessageArg Keys(params ReadOnlySpan<KeyChord> chords) => new(PlaceholderKind.Key, chords.ToArray());

    /// <summary>The first shortcut that a command has now, or the command's title when it has none.</summary>
    public static MessageArg Command(string id) => new(PlaceholderKind.Command, id);

    /// <summary>The key of the enum member that chose a stored message's text. No text shows it.</summary>
    public static MessageArg Enum(string? member) => new(PlaceholderKind.Enum, member);

    public static implicit operator MessageArg(long value) => Count(value);
    public static implicit operator MessageArg(int value) => Count(value);
    public static implicit operator MessageArg(KeyChord value) => Key(value);
    public static implicit operator MessageArg(LocalizedText? value) => Msg(value);
    public static implicit operator MessageArg(TimeSpan value) => Duration(value);
    public static implicit operator MessageArg(TimeEstimate value) => TimeLeft(value);

    /// <summary>The same type, options and value. A number is equal with a fraction of zero and without one.</summary>
    public bool Equals(MessageArg other) =>
        (_kind, Style, Max, IsUtc) == (other._kind, other.Style, other.Max, other.IsUtc)
        && (IsDouble == other.IsDouble ? _bits == other._bits : Double == other.Double)
        && (_object is KeyChord[] chords && other._object is KeyChord[] others ? chords.AsSpan().SequenceEqual(others) : Equals(_object, other._object));

    public override bool Equals(object? obj) => obj is MessageArg other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(_kind, Style, Double, _object is KeyChord[] chords ? chords.Length : _object?.GetHashCode());

    public static bool operator ==(MessageArg left, MessageArg right) => left.Equals(right);
    public static bool operator !=(MessageArg left, MessageArg right) => !left.Equals(right);

    private static MessageArg Fraction(PlaceholderKind kind, double value, byte style) =>
        new(kind, bits: BitConverter.DoubleToInt64Bits(value)) { IsDouble = true, Style = style };

    private static MessageArg Time(PlaceholderKind kind, DateTime value, DateStyle style) =>
        new(kind, bits: value.Ticks) { IsUtc = value.Kind == DateTimeKind.Utc, Style = (byte)style };

    private static byte Switch(PlaceholderKind kind, bool isSet)
    {
        var type = PlaceholderType.Of(kind);
        return isSet ? type.StyleCode(type.Styles[0]) : (byte)0;
    }
}
