using System.Globalization;
using FileCat.Core.Messages;

namespace FileCat.Core.Localization;

public static partial class Fmt
{
    private const int Kilo = 1024, Mega = Kilo * Kilo;

    /// <summary>From here on a size has a unit even in the Size column.</summary>
    private const int Compacted = 1_000_000;

    // The units that stand beside a number: those of 1,024 bytes and up, twice, and the byte.
    private const int LargestUnit = 5, FirstBinary = 6, ByteSymbol = 12;
    private static readonly int[] UnitMessages =
    [
        MessageIndex.Units_SizeKB, MessageIndex.Units_SizeMB, MessageIndex.Units_SizeGB, MessageIndex.Units_SizeTB, MessageIndex.Units_SizePB, MessageIndex.Units_SizeEB,
        MessageIndex.Units_SizeKiB, MessageIndex.Units_SizeMiB, MessageIndex.Units_SizeGiB, MessageIndex.Units_SizeTiB, MessageIndex.Units_SizePiB, MessageIndex.Units_SizeEiB,
        MessageIndex.Units_ByteSymbol,
    ];

    /// <summary>A number of bytes with its unit. A negative one is not known.</summary>
    public static string Size(long bytes, SizeStyle style = SizeStyle.Unit)
    {
        // The file list calls this for every row that it draws, so the usual case makes no string but the result.
        var rendering = Loc.Current;
        return rendering.Isolates ? Shown(MessageArg.Size(bytes, style)) : SizeText(rendering, bytes, style);
    }

    /// <summary>The format of a number box that counts whole mebibytes: the box writes its number where the 0 stands.</summary>
    public static string MebibyteBoxFormat => WithUnit(Loc.Current, FirstBinary + 1, 0, "0");

    /// <param name="average">Measured over a whole job, so that a low rate is worth a decimal.</param>
    public static string Rate(double bytesPerSecond, bool average = false) => Shown(MessageArg.Rate(bytesPerSecond, average));

    private static string SizeText(Rendering rendering, long bytes, SizeStyle style)
    {
        switch (style)
        {
            case SizeStyle.Compact when bytes < 0: return "";
            case SizeStyle.Compact when bytes < Compacted: return bytes.ToString("N0", rendering.Formats.NumberFormat);
            case SizeStyle.Compact: return Compact();
            case SizeStyle.Exact: return bytes < 0 ? Unit(rendering, MessageIndex.Units_UnknownSizeShort) : Bytes();
            case SizeStyle.BinaryWhole when bytes is > 0 and < Mega && bytes % Kilo == 0: return WithUnit(rendering, FirstBinary, bytes / Kilo, "0");
            case SizeStyle.BinaryWhole when bytes > 0 && bytes % Mega == 0: return Whole();
            case SizeStyle.Binary or SizeStyle.BinaryWhole: return Binary();
            default:
                return bytes < 0 ? Unit(rendering, MessageIndex.Units_UnknownSize)
                    : bytes < Kilo ? Bytes()
                    : bytes < Compacted ? WithUnit(rendering, 0, bytes / (double)Kilo, "0.#")
                    : Compact();
        }

        string Bytes() => Unbroken(rendering, Counted(rendering, MessageIndex.Units_Bytes, bytes));

        string Compact()
        {
            double value = bytes / (double)Kilo;
            int unit = 0;
            for (; value >= 1000 && unit < LargestUnit; unit++) value /= Kilo;
            return WithUnit(rendering, unit, value, value < 10 ? "0.0#" : value < 100 ? "0.0" : "0");
        }

        // The largest unit that needs no decimals: "2 GiB", but "1536 MiB".
        string Whole()
        {
            long value = bytes / Mega;
            int unit = FirstBinary + 1;
            for (; value % Kilo == 0 && unit < FirstBinary + LargestUnit; unit++) value /= Kilo;
            return WithUnit(rendering, unit, value, "0");
        }

        string Binary()
        {
            if (bytes < Kilo) return WithUnit(rendering, ByteSymbol, bytes, "N0");
            double value = bytes / (double)Kilo;
            int unit = FirstBinary;
            for (; value >= Kilo && unit < FirstBinary + LargestUnit; unit++) value /= Kilo;
            return WithUnit(rendering, unit, value, value >= 100 ? "0" : "0.0");
        }
    }

    private static string RateText(Rendering rendering, double bytesPerSecond, bool isAverage)
    {
        if (!double.IsFinite(bytesPerSecond) || bytesPerSecond <= 0) return Unit(rendering, MessageIndex.Units_RateZero);
        if (bytesPerSecond < 1) return Unit(rendering, MessageIndex.Units_RateBelowOne);
        if (isAverage && bytesPerSecond < Kilo)
            return Unbroken(rendering, Unit(rendering, MessageIndex.Units_RateBytes, MessageArg.Number(bytesPerSecond, NumberStyle.Decimal1)));
        long rounded = bytesPerSecond >= long.MaxValue ? long.MaxValue : (long)Math.Round(bytesPerSecond);
        return Unit(rendering, MessageIndex.Units_Rate, Part(SizeText(rendering, rounded, SizeStyle.Unit)));
    }

    private static string WithUnit(Rendering rendering, int unit, double value, string format)
    {
        var (before, after) = (rendering.Language.SizeUnits ??= ReadUnits(rendering))[unit];
        Span<char> digits = stackalloc char[48];
        return value.TryFormat(digits, out int length, format, rendering.Formats.NumberFormat)
            ? string.Concat(before, digits[..length], after)
            : before + value.ToString(format, rendering.Formats.NumberFormat) + after;
    }

    /// <summary>Splits each unit's text around its number, which any digit stands for here.</summary>
    private static (string Before, string After)[] ReadUnits(Rendering rendering)
    {
        var units = new (string, string)[UnitMessages.Length];
        for (int i = 0; i < units.Length; i++) units[i] = Around(UnitMessages[i]);
        return units;

        (string, string) Around(int message)
        {
            string text = Unbroken(rendering, Unit(rendering, message, MessageArg.Number(0, NumberStyle.Plain)));
            int number = text.IndexOf('0');
            return number < 0 ? ("", " " + Unwritable) : (text[..number], text[(number + 1)..]);
        }
    }
}
