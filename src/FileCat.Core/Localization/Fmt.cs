namespace FileCat.Core.Localization;

/// <summary>How a <c>number</c> is written.</summary>
public enum NumberStyle
{
    /// <summary>With group separators: "1,234,567".</summary>
    Integer,

    /// <summary>With at most one decimal, or two; never grouped.</summary>
    Decimal1,
    Decimal2,

    /// <summary>With exactly one decimal, or two.</summary>
    Fixed1,
    Fixed2,

    /// <summary>The digits alone, for what people type or copy: an exit code, a port, a year.</summary>
    Plain,
    TwoDigits,

    /// <summary>"0x1F".</summary>
    Hex,

    /// <summary>Grouped as in English, whatever the regional format is.</summary>
    Invariant,
}

/// <summary>How a <c>size</c> is written. 1 KB is 1,024 bytes everywhere.</summary>
public enum SizeStyle
{
    /// <summary>For a sentence: "85 bytes", "12.4 KB", "1.5 MB".</summary>
    Unit,

    /// <summary>For the Size column: the bytes alone below a million, else three figures and a unit.</summary>
    Compact,

    /// <summary>All the bytes.</summary>
    Exact,

    /// <summary>IEC units, for filecat-tui: "1.5 KiB".</summary>
    Binary,

    /// <summary>The window of a compression method or a fixed limit, without decimals: "32 KiB", "2 GiB".</summary>
    BinaryWhole,
}

/// <summary>How a <c>duration</c> is written.</summary>
public enum DurationStyle
{
    /// <summary>The two largest units: "45 s", "2 min 30 s", "1 h 5 min".</summary>
    Default,

    /// <summary>For filecat-tui: rounded up, and as wide for one value as for the next ("3 h 05 min", "2 d 04 h").</summary>
    Padded,

    /// <summary>In words: "2 minutes". It stands alone or after a colon; in a sentence some languages need another case.</summary>
    Long,
}

/// <summary>How a <c>date</c>, a <c>time</c> or a <c>dateTime</c> is written.</summary>
public enum DateStyle
{
    /// <summary>As the system writes it, with seconds.</summary>
    Regional,

    /// <summary>The same without seconds.</summary>
    RegionalMinutes,

    /// <summary>As the person wants it in FileCat's columns (<see cref="Fmt.DateFormat"/>).</summary>
    Column,

    /// <summary>The same with seconds, and without them.</summary>
    ColumnSeconds,
    ColumnMinutes,
}

/// <summary>A time that is not known exactly.</summary>
public readonly record struct TimeEstimate(TimeSpan Likely, TimeSpan Pessimistic);

/// <summary>
/// Numbers, sizes, times and lists as FileCat shows them, in its language and in the system's regional format
/// (<c>docs/design/localization/FORMATTING.md</c>). Nothing here throws: a value that cannot be written in its own form has an
/// invariant one.
/// </summary>
public static partial class Fmt
{
    private const char NoBreakSpace = (char)0x00A0;

    /// <summary>A name from outside FileCat, escaped and shortened in its middle.</summary>
    public static string Name(string? value, int max = CatalogFormat.LongestName) => Shown(MessageArg.Name(value, max));

    /// <summary>A path with its root and as many of its last names as there is room for.</summary>
    public static string Path(PathValue value, int max = CatalogFormat.LongestPath) => Shown(MessageArg.Path(value, max));

    /// <summary>What a placeholder of the value's type shows.</summary>
    private static string Shown(MessageArg value) => MessageFormatter.Format(Loc.Current, value);

    /// <summary>
    /// The text of a value without marks around it. A path, a key and a command consist of several parts, and
    /// <see cref="MessageWriter"/> writes them.
    /// </summary>
    /// <param name="rendering">One without isolates.</param>
    /// <param name="fellBack">The value has no form of its type.</param>
    internal static string TextOf(Rendering rendering, in MessageArg value, out bool fellBack)
    {
        fellBack = false;
        return value.Kind switch
        {
            PlaceholderKind.Name => OutsideText.Name(value.String, value.Max),
            PlaceholderKind.Text => OutsideText.Text(value.String, value.Max),
            PlaceholderKind.Code => OutsideText.Code(value.String),
            PlaceholderKind.Path => OutsideText.Quoted(value.String),
            PlaceholderKind.Count or PlaceholderKind.Ordinal or PlaceholderKind.Number => NumberText(rendering, value, out fellBack),
            PlaceholderKind.Percent => PercentText(rendering, value, out fellBack),
            PlaceholderKind.Size => SizeText(rendering, value.Integer, (SizeStyle)value.Style),
            PlaceholderKind.Rate => RateText(rendering, value.Double, isAverage: value.Style != 0),
            PlaceholderKind.Duration => DurationText(rendering, value.Span, (DurationStyle)value.Style),
            PlaceholderKind.TimeLeft => TimeLeftText(rendering, value.Estimate),
            _ => DateText(rendering, value.Moment, value.Kind, (DateStyle)value.Style, out fellBack),
        };
    }

    /// <summary>A message of the area <c>Units</c> or <c>Lists</c> as a part of a value.</summary>
    private static string Unit(Rendering rendering, int message, params ReadOnlySpan<MessageArg> args) =>
        Messages.MessageIndex.Table.Format(rendering, message, 0, 0, false, 0, args);

    /// <summary>A value that is written already, for a message that takes it as a part.</summary>
    private static MessageArg Part([DisplayText] string text) => MessageArg.Msg(LocalizedText.Rendered(text));

    /// <summary>One of those whose words follow a number.</summary>
    private static string Counted(Rendering rendering, int message, long count) =>
        Messages.MessageIndex.Table.Format(rendering, message, 0, count, true, 0, [MessageArg.Count(count)]);

    /// <summary>No line ends between a number and what belongs to it. English keeps its ordinary spaces.</summary>
    private static string Unbroken(Rendering rendering, string text) => rendering.IsEnglish ? text : text.Replace(' ', NoBreakSpace);
}
