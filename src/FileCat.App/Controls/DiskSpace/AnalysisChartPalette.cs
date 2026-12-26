using System.Runtime.CompilerServices;
using Avalonia.Media;
using FileCat.App.Services;
using FileCat.Core.Localization;

namespace FileCat.App.Controls.DiskSpace;

/// <summary>
/// H-02: the chart's colors. One set of fills serves every theme, so a category keeps its color when the theme
/// changes: categorical file-type hues picked for distance (in OKLab, and under protan and deutan simulation), a
/// sequential depth ramp and modification-age ramp with steadily falling lightness, a diverging growth pair, and
/// muted special entries. Fills are drawn at full strength in a lightness band that keeps each one at least 1.5:1
/// against every theme's chart panel and leaves a black or white tile outline 3:1 against both the fill and the panel.
/// Semantic warning and error tokens are never used for data categories.
/// </summary>
internal static class AnalysisChartPalette
{
    /// <summary>
    /// How a category is drawn. <c>Text</c> on <c>Chip</c> is a tile label (at least 4.5:1); <c>Border</c> is the tile's
    /// edge, 3:1 against the fill; <c>Focus</c> and <c>Mark</c> are rings 3:1 against the panel, lined with the edge;
    /// <c>Light</c> and <c>Shade</c> are the ends of the tile's cushion shading around <c>Fill</c>.
    /// </summary>
    internal sealed record Paint(Color Fill, Color Text, Color Chip, Color Border, Color Focus, Color Mark, Color Light, Color Shade);

    private static readonly ConditionalWeakTable<ThemePalette, Dictionary<string, Paint>> Cache = new();

    /// <summary>The fill of every legend category (searched offline; the rendering tests check every rule on them).</summary>
    private static readonly Dictionary<string, Color> Fills = new(StringComparer.Ordinal)
    {
        // File-type families, and folders with mixed contents.
        ["folder"] = Color.Parse("#5A5C81"), ["text"] = Color.Parse("#11B1DE"), ["code"] = Color.Parse("#2E7AE0"),
        ["image"] = Color.Parse("#A259BB"), ["audio"] = Color.Parse("#329B55"), ["video"] = Color.Parse("#7E3955"),
        ["archive"] = Color.Parse("#D2981D"), ["executable"] = Color.Parse("#D7682D"), ["document"] = Color.Parse("#868AF6"),
        ["other-type"] = Color.Parse("#8BAE6C"),
        // Depth from the top, light to dark.
        ["depth-0"] = Color.Parse("#8CD1FE"), ["depth-1"] = Color.Parse("#82BADD"), ["depth-3"] = Color.Parse("#439FDB"),
        ["depth-6"] = Color.Parse("#3779C5"), ["depth-11"] = Color.Parse("#295999"),
        // Modification age, new (light) to old (dark), and timestamps in the future.
        ["age-7"] = Color.Parse("#55C8A7"), ["age-30"] = Color.Parse("#34A8B5"), ["age-180"] = Color.Parse("#4986C9"),
        ["age-365"] = Color.Parse("#6B6AB7"), ["age-old"] = Color.Parse("#765795"), ["age-future"] = Color.Parse("#C3AD45"),
        // Growth: a diverging up/down pair, then the other kinds of change.
        ["growth-up"] = Color.Parse("#3478D5"), ["growth-down"] = Color.Parse("#E18533"), ["growth-added"] = Color.Parse("#2EA46D"),
        ["growth-removed"] = Color.Parse("#C55595"), ["growth-attribution"] = Color.Parse("#8A7FEE"), ["growth-moved"] = Color.Parse("#1AACC2"),
        ["growth-stable"] = Color.Parse("#9AAD94"), ["growth-unknown"] = Color.Parse("#C8B13F"),
        // Entries every mode can show.
        ["unknown"] = Color.Parse("#D1C3BD"), ["shared"] = Color.Parse("#9B8CAF"), ["directory-allocation"] = Color.Parse("#705A37"),
        ["other"] = Color.Parse("#707D77"),
    };

    /// <summary>The fill of a legend category; a key without one draws as "other".</summary>
    internal static Color FillOf(string key) => Fills.TryGetValue(key, out var fill) ? fill : Fills["other"];

    internal static Paint For(string key, ThemePalette palette)
    {
        var colors = Cache.GetOrCreateValue(palette);
        lock (colors)
        {
            if (colors.TryGetValue(key, out var existing)) return existing;
            var paint = Create(FillOf(key), palette);
            colors.Add(key, paint); return paint;
        }
    }

    /// <summary>What a category begins with that is the tint of another one.</summary>
    [Technical]
    internal const string TintPrefix = "tint:";

    /// <summary>
    /// A folder tile tinted by its dominant content (H-02): the content's fill half mixed into the panel, so it reads as
    /// a container of that kind without passing for a file of it. Tints are not legend fills.
    /// </summary>
    internal static Paint Tint(string dominant, ThemePalette palette)
    {
        var colors = Cache.GetOrCreateValue(palette);
        string key = TintPrefix + dominant;
        lock (colors)
        {
            if (colors.TryGetValue(key, out var existing)) return existing;
            var paint = Create(OkLab.Mix(Panel(palette), FillOf(dominant), .5), palette);
            colors.Add(key, paint); return paint;
        }
    }

    private static Paint Create(Color fill, ThemePalette palette)
    {
        Color panel = Panel(palette);
        Color black = Colors.Black, white = Colors.White;
        // The label is black or white, whichever reads better on the fill: at least 4.58:1 for any fill. It sits on a chip
        // a step further from the text than the fill, so the cushion shading never thins it.
        Color text = ThemeManager.Contrast(black, fill) >= ThemeManager.Contrast(white, fill) ? black : white;
        Color chip = OkLab.Lighten(fill, text == black ? .07 : -.07);
        // The tile's edge stands 3:1 off the fill, and the tile stands 3:1 off the panel through its edge or its fill. The
        // label's color does both except near a dark blue panel, where the other one does.
        Color other = text == black ? white : black;
        Color edge = SetsOff(text) || !SetsOff(other) ? text : other;
        // Focus and marks draw a ring that stands out from the panel, lined inside with the edge.
        Color ring = ThemeManager.Contrast(black, panel) >= ThemeManager.Contrast(white, panel) ? black : white;
        return new Paint(fill, text, chip, edge, Ring(Color.Parse(palette.FocusBorder)), Ring(Color.Parse(palette.TextMarked)),
            OkLab.Lighten(fill, .05), OkLab.Lighten(fill, -.06));
        bool SetsOff(Color candidate) => ThemeManager.Contrast(candidate, fill) >= 3 &&
            (ThemeManager.Contrast(candidate, panel) >= 3 || ThemeManager.Contrast(fill, panel) >= 3);
        Color Ring(Color preferred) => ThemeManager.Contrast(preferred, panel) >= 3 ? preferred : ring;
    }

    internal static Color Panel(ThemePalette palette) => ThemeManager.Opaque(Color.Parse(palette.Panel), Color.Parse(palette.Window));
    internal static Color On(Color background, Color preferred) => ThemeManager.Contrast(preferred, background) >= 4.5 ? preferred :
        ThemeManager.Contrast(Colors.Black, background) >= ThemeManager.Contrast(Colors.White, background) ? Colors.Black : Colors.White;

    /// <summary>OKLab (Björn Ottosson, 2020) for perceptual lightness steps and mixes.</summary>
    internal static class OkLab
    {
        internal static (double L, double A, double B) From(Color color)
        {
            double r = Linear(color.R), g = Linear(color.G), b = Linear(color.B);
            double l = Math.Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
            double m = Math.Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
            double s = Math.Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
            return (0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s,
                1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s,
                0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s);
        }

        internal static Color To(double lightness, double a, double b)
        {
            double l = lightness + 0.3963377774 * a + 0.2158037573 * b;
            double m = lightness - 0.1055613458 * a - 0.0638541728 * b;
            double s = lightness - 0.0894841775 * a - 1.2914855480 * b;
            l *= l * l; m *= m * m; s *= s * s;
            return Color.FromRgb(Encode(4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s),
                Encode(-1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s),
                Encode(-0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s));
        }

        /// <summary>The same hue and chroma, <paramref name="step"/> lighter (negative: darker) in OKLab lightness.</summary>
        internal static Color Lighten(Color color, double step)
        {
            var (l, a, b) = From(color);
            return To(Math.Clamp(l + step, 0, 1), a, b);
        }

        internal static Color Mix(Color from, Color to, double amount)
        {
            var x = From(from); var y = From(to);
            return To(x.L + (y.L - x.L) * amount, x.A + (y.A - x.A) * amount, x.B + (y.B - x.B) * amount);
        }

        private static double Linear(byte channel)
        {
            double c = channel / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        private static byte Encode(double linear)
        {
            double c = Math.Clamp(linear, 0, 1);
            c = c <= 0.0031308 ? 12.92 * c : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055;
            return (byte)Math.Round(c * 255);
        }
    }
}
