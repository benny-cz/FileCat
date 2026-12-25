// l10n-file: technical (the localization runtime itself: patterns and stored values)
using System.Globalization;
using System.Text.RegularExpressions;
using FileCat.Core.Messages;

namespace FileCat.Core.Localization;

public static partial class Fmt
{
    private const string SystemFormat = "Culture";
    private const int Minute = 60, Hour = 60 * Minute, Day = 24 * Hour;

    /// <summary>The dates of FileCat's columns: "Culture", which is the system's format, or a .NET one.</summary>
    public static string DateFormat { get; set; } = SystemFormat;

    public static string Duration(TimeSpan value, DurationStyle style = DurationStyle.Default) => Shown(MessageArg.Duration(value, style));

    /// <summary>The time that a job still needs, as a phrase: "about 2 min", "2–4 min".</summary>
    public static string TimeLeft(TimeEstimate value) => Shown(MessageArg.TimeLeft(value));

    public static string DateAndTime(DateTime local, DateStyle style = DateStyle.Regional) => Shown(MessageArg.DateAndTime(local, style));

    /// <param name="style"><see cref="DateStyle.Regional"/> or <see cref="DateStyle.Column"/>.</param>
    public static string Date(DateTime local, DateStyle style = DateStyle.Regional) => Shown(MessageArg.Date(local, style));

    /// <param name="style"><see cref="DateStyle.Regional"/> or <see cref="DateStyle.RegionalMinutes"/>.</param>
    public static string Time(DateTime local, DateStyle style = DateStyle.Regional) => Shown(MessageArg.Time(local, style));

    private static string DurationText(Rendering rendering, TimeSpan value, DurationStyle style) => style switch
    {
        DurationStyle.Padded => PaddedText(rendering, value),
        DurationStyle.Long => InWords(rendering, WholeSeconds(value)),
        _ => DurationText(rendering, WholeSeconds(value)),
    };

    private static long WholeSeconds(TimeSpan value) => (long)Math.Round(value.TotalSeconds, MidpointRounding.AwayFromZero);

    private static string DurationText(Rendering rendering, long seconds)
    {
        if (seconds < Minute) return Unit(rendering, MessageIndex.Units_DurationS, Digits(seconds));
        var (whole, rest) = seconds < Hour ? Math.DivRem(seconds, Minute) : Math.DivRem(seconds / Minute, Hour / Minute);
        return (seconds < Hour, rest) switch
        {
            (true, 0) => Unit(rendering, MessageIndex.Units_DurationMin, Digits(whole)),
            (true, _) => Unit(rendering, MessageIndex.Units_DurationMinS, Digits(whole), Digits(rest)),
            (false, 0) => Unit(rendering, MessageIndex.Units_DurationH, Digits(whole)),
            (false, _) => Unit(rendering, MessageIndex.Units_DurationHMin, Digits(whole), Digits(rest)),
        };
    }

    /// <summary>Each unit is rounded up, so that a remaining time is never shown as none.</summary>
    private static string PaddedText(Rendering rendering, TimeSpan value)
    {
        if (value.TotalSeconds < Minute) return Unit(rendering, MessageIndex.Units_DurationS, Digits((long)Math.Ceiling(Math.Max(0, value.TotalSeconds))));
        long minutes = (long)Math.Ceiling(value.TotalMinutes);
        if (minutes < 60) return Unit(rendering, MessageIndex.Units_DurationMin, Digits(minutes));
        if (minutes < 48 * 60) return Unit(rendering, MessageIndex.Units_DurationHMin, Digits(minutes / 60), Digits(minutes % 60, NumberStyle.TwoDigits));
        long hours = (long)Math.Ceiling(value.TotalHours);
        return Unit(rendering, MessageIndex.Units_DurationDH, Digits(hours / 24), Digits(hours % 24, NumberStyle.TwoDigits));
    }

    /// <summary>The two largest units that are not zero; the smaller one is rounded, which can make it one of the larger.</summary>
    private static string InWords(Rendering rendering, long seconds)
    {
        if (seconds < Minute) return Counted(rendering, MessageIndex.Units_Seconds, seconds);
        while (true)
        {
            var units = UnitsOf(seconds);
            if (units.Count > 2)
            {
                int smaller = units[1].Length;
                seconds = (seconds + smaller / 2) / smaller * smaller;
                continue;
            }
            string largest = Counted(rendering, units[0].Message, units[0].Count);
            return units.Count == 1 ? largest : Unit(rendering, MessageIndex.Lists_ListPlain, Part(largest), Part(Counted(rendering, units[1].Message, units[1].Count)));
        }

        static List<TimeUnit> UnitsOf(long seconds) =>
            [.. new TimeUnit[]
            {
                new(MessageIndex.Units_Days, Day, seconds / Day),
                new(MessageIndex.Units_Hours, Hour, seconds % Day / Hour),
                new(MessageIndex.Units_Minutes, Minute, seconds % Hour / Minute),
                new(MessageIndex.Units_Seconds, 1, seconds % Minute),
            }.Where(u => u.Count > 0)];
    }

    /// <summary>A part of a duration: so many units, each of so many seconds.</summary>
    private sealed record TimeUnit(int Message, int Length, long Count);

    /// <summary>A longer time is rounded more coarsely, so that the text does not change with every second.</summary>
    private static string TimeLeftText(Rendering rendering, TimeEstimate value)
    {
        long low = Rounded(value.Likely.TotalSeconds), high = Rounded(Math.Max(value.Likely.TotalSeconds, value.Pessimistic.TotalSeconds));
        if (high < 10) return Unit(rendering, MessageIndex.Units_TimeAFewSeconds);
        if (high <= low * 1.15 || high - low <= 10) return Unit(rendering, MessageIndex.Units_TimeAbout, Part(DurationText(rendering, low)));
        if (low < 10) return Unit(rendering, MessageIndex.Units_TimeUpTo, Part(DurationText(rendering, high)));
        if (high < Minute) return Unit(rendering, MessageIndex.Units_TimeRangeS, Digits(low), Digits(high));
        if (low >= 2 * Minute && high < Hour && low % Minute == 0 && high % Minute == 0)
            return Unit(rendering, MessageIndex.Units_TimeRangeMin, Digits(low / Minute), Digits(high / Minute));
        return Unit(rendering, MessageIndex.Units_TimeRange, Part(DurationText(rendering, low)), Part(DurationText(rendering, high)));

        static long Rounded(double seconds)
        {
            int step = seconds switch { < Minute => 5, < 2 * Minute => 10, < 10 * Minute => 30, < Hour => Minute, < 10 * Hour => 5 * Minute, _ => 30 * Minute };
            return (long)Math.Round(seconds / step) * step;
        }
    }

    private static MessageArg Digits(long value, NumberStyle style = NumberStyle.Plain) => MessageArg.Number(value, style);

    private static string DateText(Rendering rendering, DateTime local, PlaceholderKind kind, DateStyle style, out bool fellBack)
    {
        fellBack = false;
        if (!rendering.IsRecord)
        {
            bool isColumn = style is DateStyle.Column or DateStyle.ColumnSeconds or DateStyle.ColumnMinutes && DateFormat != SystemFormat;
            try
            {
                string text = isColumn
                    ? local.ToString(ColumnFormat(DateFormat, kind, style), rendering.Language.DateNames)
                    : local.ToString(SystemFormatOf(kind, style), rendering.Formats.Dates);
                return TextDirection.StripControls(text);
            }
            catch (Exception ex) when (ex is FormatException or ArgumentOutOfRangeException)
            {
                // The format is none, or the calendar of the region does not reach that far.
                fellBack = true;
            }
        }
        return local.ToString((kind, HasSeconds(style)) switch
        {
            (PlaceholderKind.Date, _) => "yyyy-MM-dd",
            (PlaceholderKind.Time, true) => "HH:mm:ss",
            (PlaceholderKind.Time, false) => "HH:mm",
            (_, true) => "yyyy-MM-dd HH:mm:ss",
            (_, false) => "yyyy-MM-dd HH:mm",
        }, CultureInfo.InvariantCulture);
    }

    private static bool HasSeconds(DateStyle style) => style is not (DateStyle.RegionalMinutes or DateStyle.ColumnMinutes);

    private static string SystemFormatOf(PlaceholderKind kind, DateStyle style) => (kind, HasSeconds(style)) switch
    {
        (PlaceholderKind.Date, _) => "d",
        (PlaceholderKind.Time, true) => "T",
        (PlaceholderKind.Time, false) => "t",
        (_, true) => "G",
        (_, false) => "g",
    };

    /// <summary>The format that a person has written, with as much of the time as the value has.</summary>
    private static string ColumnFormat(string format, PlaceholderKind kind, DateStyle style)
    {
        if (kind == PlaceholderKind.Date)
        {
            int time = format.IndexOfAny(['H', 'h', 'm', 's', 't', 'f', 'F']);
            string date = (time < 0 ? format : format[..time]).TrimEnd(' ', ',', 'T', '-', '/', '.', ':');
            return date.Length > 0 ? date : "d";
        }
        return style switch
        {
            DateStyle.ColumnSeconds when format.Contains("mm", StringComparison.Ordinal) && !format.Contains("ss", StringComparison.Ordinal) =>
                format.Replace("mm", "mm:ss", StringComparison.Ordinal),
            DateStyle.ColumnMinutes => Seconds.Replace(format, "") is { Length: > 0 } minutes ? minutes : "g",
            _ => format,
        };
    }

    [GeneratedRegex(@"[:.]?s{1,2}([.,][fF]+)?")]
    private static partial Regex Seconds { get; }
}
