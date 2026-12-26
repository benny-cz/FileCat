// l10n-file: technical (the localization runtime itself: names of environment variables)
using System.Globalization;

namespace FileCat.Core.Localization;

/// <summary>
/// How the operating system wants numbers and dates written, whatever language FileCat's texts are in. Linux can name one
/// culture for each.
/// </summary>
public sealed class RegionalFormat
{
    private static RegionalFormat? s_ofCulture;

    private RegionalFormat(CultureInfo numbers, CultureInfo dates)
    {
        (Numbers, Dates) = (numbers, dates);
        NumberFormat = Plain(numbers.NumberFormat);
    }

    /// <summary>The format of logs and of stored texts.</summary>
    public static RegionalFormat Invariant { get; } = new(CultureInfo.InvariantCulture, CultureInfo.InvariantCulture);

    public CultureInfo Numbers { get; }
    public CultureInfo Dates { get; }

    /// <summary>
    /// The signs of <see cref="Numbers"/>, except that the minus is always "-" and that no sign holds a character that only
    /// sets a direction.
    /// </summary>
    internal NumberFormatInfo NumberFormat { get; }

    /// <summary>The format that the system asks for (<c>docs/design/localization/FORMATTING.md</c> §1).</summary>
    /// <param name="environment">Reads an environment variable.</param>
    /// <param name="current">The culture that the runtime has chosen.</param>
    /// <param name="unix">The variables decide: .NET takes neither LC_NUMERIC nor LC_TIME into account.</param>
    internal static RegionalFormat Detect(Func<string, string?> environment, CultureInfo current, bool unix)
    {
        return unix ? new RegionalFormat(For("LC_NUMERIC"), For("LC_TIME")) : new RegionalFormat(current, current);

        CultureInfo For(string category) =>
            new[] { "LC_ALL", category, "LANG" }.Select(v => Culture(environment(v))).FirstOrDefault(c => c is not null) ?? current;
    }

    /// <summary>The format of one culture. The last one is kept, because a test host asks at every use.</summary>
    internal static RegionalFormat Of(CultureInfo culture)
    {
        if (s_ofCulture is { } last && ReferenceEquals(last.Numbers, culture)) return last;
        var format = new RegionalFormat(culture, culture);
        if (culture.IsReadOnly) s_ofCulture = format;
        return format;
    }

    /// <param name="numbers">A culture's name.</param>
    internal static RegionalFormat ForTest(string numbers, string? dates = null) =>
        new(CultureInfo.GetCultureInfo(numbers), CultureInfo.GetCultureInfo(dates ?? numbers));

    /// <summary>Null for a variable that is unset, empty or names a culture that the system does not know.</summary>
    private static CultureInfo? Culture(string? locale)
    {
        if (string.IsNullOrEmpty(locale)) return null;
        if (PosixLocale.IsInvariant(locale)) return CultureInfo.InvariantCulture;
        try
        {
            return CultureInfo.GetCultureInfo(PosixLocale.ToTag(locale), predefinedOnly: true);
        }
        catch (CultureNotFoundException)
        {
            return null;
        }
    }

    private static NumberFormatInfo Plain(NumberFormatInfo culture)
    {
        var plain = (NumberFormatInfo)culture.Clone();
        plain.NegativeSign = "-";
        plain.PositiveSign = TextDirection.StripControls(plain.PositiveSign);
        plain.NumberDecimalSeparator = Mark(plain.NumberDecimalSeparator);
        plain.NumberGroupSeparator = TextDirection.StripControls(plain.NumberGroupSeparator);
        plain.PercentDecimalSeparator = Mark(plain.PercentDecimalSeparator);
        plain.PercentGroupSeparator = TextDirection.StripControls(plain.PercentGroupSeparator);
        plain.PercentSymbol = TextDirection.StripControls(plain.PercentSymbol);
        return NumberFormatInfo.ReadOnly(plain);

        // A number's format has to have a decimal mark.
        static string Mark(string mark) => TextDirection.StripControls(mark) is { Length: > 0 } visible ? visible : ".";
    }
}
