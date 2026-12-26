using System.Globalization;

namespace FileCat.Core.Localization;

public static partial class Fmt
{
    private const string Unwritable = "?";

    /// <summary>A number of things.</summary>
    public static string Count(long value) => Shown(MessageArg.Count(value));

    public static string Number(long value, NumberStyle style = NumberStyle.Integer) => Shown(MessageArg.Number(value, style));

    public static string Number(double value, NumberStyle style) => Shown(MessageArg.Number(value, style));

    /// <summary>A place in an order, as a number.</summary>
    public static string Ordinal(long value) => Shown(MessageArg.Ordinal(value));

    /// <summary>The sign and its place are the regional format's.</summary>
    /// <param name="fraction">1 for the whole.</param>
    public static string Percent(double fraction, bool decimal1 = false) => Shown(MessageArg.Percent(fraction, decimal1));

    private static string NumberText(Rendering rendering, in MessageArg value, out bool fellBack)
    {
        var style = value.Kind == PlaceholderKind.Number ? (NumberStyle)value.Style : value.Style == 0 ? NumberStyle.Integer : NumberStyle.Invariant;
        fellBack = !double.IsFinite(value.Double);
        if (fellBack) return Unwritable;
        // l10n: technical (the notation of a hexadecimal number)
        if (style == NumberStyle.Hex) return "0x" + (value.IsDouble ? (long)value.Double : value.Integer).ToString("X", CultureInfo.InvariantCulture);
        string format = style switch
        {
            NumberStyle.Decimal1 => "0.#",
            NumberStyle.Decimal2 => "0.##",
            NumberStyle.Fixed1 => "0.0",
            NumberStyle.Fixed2 => "0.00",
            NumberStyle.Plain => "0",
            NumberStyle.TwoDigits => "00",
            _ => "N0",
        };
        var signs = style == NumberStyle.Invariant ? NumberFormatInfo.InvariantInfo : rendering.Formats.NumberFormat;
        return value.IsDouble ? value.Double.ToString(format, signs) : value.Integer.ToString(format, signs);
    }

    private static string PercentText(Rendering rendering, in MessageArg value, out bool fellBack)
    {
        fellBack = !double.IsFinite(value.Double);
        return fellBack ? Unwritable : Unbroken(rendering, value.Double.ToString(value.Style == 0 ? "P0" : "P1", rendering.Formats.NumberFormat));
    }
}
