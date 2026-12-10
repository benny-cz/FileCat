using System.Globalization;

namespace FileCat.Themes;

/// <summary>An opaque sRGB color.</summary>
public readonly record struct Rgb(byte R, byte G, byte B)
{
    public static readonly Rgb White = new(255, 255, 255), Black = new(0, 0, 0);

    /// <summary>"#RRGGBB".</summary>
    public string Hex => string.Create(CultureInfo.InvariantCulture, $"#{R:X2}{G:X2}{B:X2}");

    public override string ToString() => Hex;

    /// <summary>A packed 0xRRGGBB value.</summary>
    public int Packed => R << 16 | G << 8 | B;

    public static Rgb FromPacked(int value) => new((byte)(value >> 16), (byte)(value >> 8), (byte)value);
}

/// <summary>
/// The color math both front ends share (spec §3.2 and §3.3), over plain RGB: WCAG contrast, flattening a translucent
/// token, the OKLab distance and the OKLCh chroma nudge, white or black on a color, and the desktop's legible blend.
/// The OKLab constants and rounding follow the review's palette_math.py, so its published values are reproduced exactly.
/// </summary>
public static class ThemeColor
{
    /// <summary>Parses "#RRGGBB" (opaque) or the desktop's "#AARRGGBB": the alpha and the color.</summary>
    public static (byte Alpha, Rgb Color) ParseArgb(string hex)
    {
        string digits = hex.TrimStart('#');
        int Byte(int at) => int.Parse(digits.AsSpan(at, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return digits.Length switch
        {
            6 => (255, new Rgb((byte)Byte(0), (byte)Byte(2), (byte)Byte(4))),
            8 => ((byte)Byte(0), new Rgb((byte)Byte(2), (byte)Byte(4), (byte)Byte(6))),
            _ => throw new FormatException("A theme color is #RRGGBB or #AARRGGBB: " + hex),
        };
    }

    /// <summary>A token's color as drawn over <paramref name="under"/>: a translucent token made solid.</summary>
    public static Rgb Opaque(string hex, Rgb under)
    {
        var (alpha, color) = ParseArgb(hex);
        return Opaque(color, alpha, under);
    }

    /// <summary>A color with <paramref name="alpha"/> laid over another, each channel rounded half to even.</summary>
    public static Rgb Opaque(Rgb over, byte alpha, Rgb under)
    {
        double a = alpha / 255.0;
        byte Mix(byte top, byte bottom) => (byte)Math.Round(top * a + bottom * (1 - a));
        return new Rgb(Mix(over.R, under.R), Mix(over.G, under.G), Mix(over.B, under.B));
    }

    /// <summary>A token flattened over the theme's window color, as the spec measures every role.</summary>
    public static Rgb Flat(this ThemeTokens tokens, string hex) => Opaque(hex, ParseArgb(tokens.Window).Color);

    private static double Linear(byte value)
    {
        double s = value / 255.0;
        return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
    }

    /// <summary>WCAG 2 relative luminance.</summary>
    public static double Luminance(Rgb c) => 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);

    /// <summary>WCAG's contrast ratio between two solid colors, from 1 to 21.</summary>
    public static double Contrast(Rgb a, Rgb b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    /// <summary>OKLab coordinates (Björn Ottosson's matrices, as palette_math.py).</summary>
    public static (double L, double A, double B) OkLab(Rgb c)
    {
        double r = Linear(c.R), g = Linear(c.G), b = Linear(c.B);
        double l = 0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b;
        double m = 0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b;
        double s = 0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b;
        static double Root(double v) => Math.CopySign(Math.Pow(Math.Abs(v), 1.0 / 3), v);
        l = Root(l);
        m = Root(m);
        s = Root(s);
        return (0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s,
            1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s,
            0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s);
    }

    /// <summary>The Euclidean distance in OKLab (the spec's ΔE).</summary>
    public static double DeltaE(Rgb a, Rgb b)
    {
        var (l1, a1, b1) = OkLab(a);
        var (l2, a2, b2) = OkLab(b);
        return Math.Sqrt((l1 - l2) * (l1 - l2) + (a1 - a2) * (a1 - a2) + (b1 - b2) * (b1 - b2));
    }

    /// <summary>OKLCh chroma.</summary>
    public static double Chroma(Rgb c)
    {
        var (_, a, b) = OkLab(c);
        return Math.Sqrt(a * a + b * b);
    }

    /// <summary>The sRGB color at these OKLab coordinates, or null outside the gamut.</summary>
    public static Rgb? FromOkLab(double lightness, double a, double b)
    {
        double l = lightness + 0.3963377774 * a + 0.2158037573 * b;
        double m = lightness - 0.1055613458 * a - 0.0638541728 * b;
        double s = lightness - 0.0894841775 * a - 1.2914855480 * b;
        l = l * l * l;
        m = m * m * m;
        s = s * s * s;
        double r = 4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s;
        double g = -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s;
        double bl = -0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s;
        static bool Outside(double v) => v < -1e-9 || v > 1 + 1e-9;
        if (Outside(r) || Outside(g) || Outside(bl)) return null;
        static byte Encode(double v)
        {
            v = Math.Clamp(v, 0.0, 1.0);
            double e = v <= 0.0031308 ? 12.92 * v : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055;
            return (byte)Math.Round(e * 255);
        }
        return new Rgb(Encode(r), Encode(g), Encode(bl));
    }

    /// <summary>Colors with less chroma than this have no hue to keep, so they cannot be nudged.</summary>
    public const double NudgeMinimumChroma = 0.02;

    /// <summary>
    /// The spec's nudge (§3.3): a candidate that passes its contrast gate but sits within <paramref name="distance"/> of
    /// body text has its OKLCh chroma raised in steps of 0.002, up to 0.4, at constant lightness and hue, until it is that
    /// far from <paramref name="body"/> and still reaches <paramref name="contrast"/> on <paramref name="page"/>. The color
    /// itself when it is already apart; null when it has no hue or leaves the sRGB gamut first.
    /// </summary>
    public static Rgb? Nudge(Rgb color, Rgb body, Rgb page, double distance, double contrast = 4.5)
    {
        if (DeltaE(color, body) >= distance) return color;
        var (l, a, b) = OkLab(color);
        double chroma = Math.Sqrt(a * a + b * b);
        if (chroma < NudgeMinimumChroma) return null;
        double hue = Math.Atan2(b, a);
        for (double c = chroma; c < 0.4;)
        {
            c += 0.002;
            if (FromOkLab(l, c * Math.Cos(hue), c * Math.Sin(hue)) is not { } candidate) return null;
            if (DeltaE(candidate, body) >= distance && Contrast(candidate, page) >= contrast) return candidate;
        }
        return null;
    }

    /// <summary>White or black text on a color: white where it reaches 4.5:1 or is not worse than black.</summary>
    public static Rgb OnColor(Rgb background)
    {
        double onWhite = Contrast(Rgb.White, background), onBlack = Contrast(Rgb.Black, background);
        return onWhite >= 4.5 || onWhite >= onBlack ? Rgb.White : Rgb.Black;
    }

    /// <summary>A blend from <paramref name="from"/> toward <paramref name="to"/> by <paramref name="fraction"/>, rounded per channel.</summary>
    public static Rgb Mix(Rgb from, Rgb to, double fraction)
    {
        byte Channel(byte a, byte b) => (byte)Math.Round(a + (b - a) * fraction);
        return new Rgb(Channel(from.R, to.R), Channel(from.G, to.G), Channel(from.B, to.B));
    }

    /// <summary>
    /// <paramref name="color"/> as text on every one of <paramref name="surfaces"/>: unchanged where it reads at 4.5:1, else
    /// blended toward white (on dark surfaces) or black (on light ones) by the smallest of 40 steps that reads everywhere.
    /// </summary>
    public static Rgb Legible(Rgb color, IReadOnlyList<Rgb> surfaces)
    {
        bool Reads(Rgb ink) => surfaces.All(surface => Contrast(ink, surface) >= 4.5);
        if (Reads(color)) return color;
        var toward = surfaces.Min(surface => Contrast(Rgb.White, surface)) >= surfaces.Min(surface => Contrast(Rgb.Black, surface))
            ? Rgb.White : Rgb.Black;
        for (int step = 1; step <= 40; step++)
        {
            var mixed = Mix(color, toward, step / 40.0);
            if (Reads(mixed)) return mixed;
        }
        return toward;
    }
}
