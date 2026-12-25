using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using FileCat.App.Controls.DiskSpace;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// H-02: chart fills carry their categories in every theme and color mode, also for protan and deutan color vision.
public sealed partial class AnalysisRenderingTests
{
    /// <summary>
    /// Color science for the checks, kept apart from the product's own: OKLab (Ottosson 2020) on linear sRGB, and
    /// Machado, Oliveira and Fernandes (2009) dichromacy at severity 1.0, applied to linear RGB.
    /// </summary>
    private static class ColorScience
    {
        internal static readonly double[,] Protan = { { 0.152286, 1.052583, -0.204868 }, { 0.114503, 0.786281, 0.099216 }, { -0.003882, -0.048116, 1.051998 } };
        internal static readonly double[,] Deutan = { { 0.367322, 0.860646, -0.227968 }, { 0.280085, 0.672501, 0.047413 }, { -0.011820, 0.042940, 0.968881 } };

        private static double Linear(byte channel)
        {
            double c = channel / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        private static (double L, double A, double B) OkLab(double r, double g, double b)
        {
            double l = Math.Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
            double m = Math.Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
            double s = Math.Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
            return (0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s, 1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s,
                0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s);
        }

        internal static (double L, double A, double B) OkLab(Color color) => OkLab(Linear(color.R), Linear(color.G), Linear(color.B));

        internal static (double L, double A, double B) Simulated(Color color, double[,] matrix)
        {
            double[] rgb = [Linear(color.R), Linear(color.G), Linear(color.B)];
            double Row(int row) => Math.Clamp(matrix[row, 0] * rgb[0] + matrix[row, 1] * rgb[1] + matrix[row, 2] * rgb[2], 0, 1);
            return OkLab(Row(0), Row(1), Row(2));
        }

        internal static double Distance((double L, double A, double B) x, (double L, double A, double B) y) =>
            Math.Sqrt((x.L - y.L) * (x.L - y.L) + (x.A - y.A) * (x.A - y.A) + (x.B - y.B) * (x.B - y.B));
    }

    private static readonly string[] DepthRamp = ["depth-0", "depth-1", "depth-3", "depth-6", "depth-11"];
    private static readonly string[] AgeRamp = ["age-7", "age-30", "age-180", "age-365", "age-old"];

    [AvaloniaFact]
    public void ChartFillsStayApartAndReadableInEveryThemeAndColorMode()
    {
        string requested = ThemeManager.RequestedName;
        try
        {
            ThemeManager.Apply("System");
            var themes = ThemePalette.All.Select(theme => (theme.Name, Palette: theme)).Append(("System", ThemeManager.Current)).ToArray();
            foreach (var (name, theme) in themes)
            {
                var panel = AnalysisChartPalette.Panel(theme);
                foreach (var dimension in Enum.GetValues<AnalysisColorDimension>())
                {
                    var legend = AnalysisChartColors.Legend(dimension);
                    var paints = legend.Select(category => AnalysisChartPalette.For(category.Key, theme)).ToArray();
                    string[] ramp = dimension switch
                    {
                        AnalysisColorDimension.HierarchyDepth => DepthRamp,
                        AnalysisColorDimension.ModifiedAge => AgeRamp,
                        _ => []
                    };
                    for (int i = 0; i < legend.Length; i++)
                    for (int j = i + 1; j < legend.Length; j++)
                    {
                        string pair = $"{name}/{dimension}: {legend[i].Key} vs {legend[j].Key}";
                        int a = Array.IndexOf(ramp, legend[i].Key), b = Array.IndexOf(ramp, legend[j].Key);
                        bool adjacent = a >= 0 && b >= 0 && Math.Abs(a - b) == 1;
                        double distance = ColorScience.Distance(ColorScience.OkLab(paints[i].Fill), ColorScience.OkLab(paints[j].Fill));
                        Assert.True(distance >= (adjacent ? 0.05 : 0.10), $"{pair}: ΔE {distance:F3}");
                        if (dimension != AnalysisColorDimension.FileType) continue;
                        foreach (var (vision, matrix) in new[] { ("protan", ColorScience.Protan), ("deutan", ColorScience.Deutan) })
                        {
                            double seen = ColorScience.Distance(ColorScience.Simulated(paints[i].Fill, matrix), ColorScience.Simulated(paints[j].Fill, matrix));
                            Assert.True(seen >= 0.06, $"{pair}: {vision} ΔE {seen:F3}");
                        }
                    }
                    // The ramps grow steadily darker: lightness falls at every step.
                    for (int step = 1; step < ramp.Length; step++)
                        Assert.True(ColorScience.OkLab(AnalysisChartPalette.For(ramp[step - 1], theme).Fill).L > ColorScience.OkLab(AnalysisChartPalette.For(ramp[step], theme).Fill).L,
                            $"{name}/{dimension}: {ramp[step - 1]} is not lighter than {ramp[step]}");
                    if (dimension == AnalysisColorDimension.Growth)
                        foreach (var (vision, matrix) in new[] { ("protan", ColorScience.Protan), ("deutan", ColorScience.Deutan) })
                        {
                            double seen = ColorScience.Distance(ColorScience.Simulated(AnalysisChartPalette.For("growth-up", theme).Fill, matrix),
                                ColorScience.Simulated(AnalysisChartPalette.For("growth-down", theme).Fill, matrix));
                            Assert.True(seen >= 0.10, $"{name}: growth up vs down {vision} ΔE {seen:F3}");
                        }
                    for (int i = 0; i < legend.Length; i++)
                    {
                        Assert.True(ThemeManager.Contrast(paints[i].Fill, panel) >= 1.5, $"{name}/{dimension}/{legend[i].Key}: fill against the panel");
                        Assert.True(ThemeManager.Contrast(paints[i].Text, paints[i].Chip) >= 4.5, $"{name}/{dimension}/{legend[i].Key}: label on its chip");
                    }
                }
            }
            // One set of fills serves every theme, so a category keeps its color when the theme changes.
            foreach (var category in AnalysisChartColors.Legend(AnalysisColorDimension.FileType))
                Assert.Single(ThemePalette.All.Select(theme => AnalysisChartPalette.For(category.Key, theme).Fill).Distinct());
        }
        finally { ThemeManager.Apply(requested); }
    }

    [AvaloniaFact]
    public async Task FoldersAreTintedByTheirDominantContentAndTheTileUnderThePointerLightsUp()
    {
        using var styles = new ProductStyles();
        using var model = new DiskSpaceViewModel(Fixture()); await model.RebuildAsync(true);
        var window = new DiskSpaceWindow { Width = 1180, Height = 780 };
        try
        {
            window.AddSession(model); window.Show(); Frame(window);
            var tree = model.Tree!;
            // "Photos" holds one picture; "Projects" a code file (64 KiB) and an unknown file (100 B).
            Assert.Equal("image", AnalysisChartControl.DominantFamily(tree, "n:3"));
            Assert.Equal("code", AnalysisChartControl.DominantFamily(tree, "n:2"));
            Assert.Equal("code", AnalysisChartControl.DominantFamily(tree, "n:1"));
            var tint = AnalysisChartPalette.Tint("image", ThemeManager.Current);
            Assert.NotEqual(AnalysisChartPalette.For("image", ThemeManager.Current).Fill, tint.Fill);
            Assert.True(ThemeManager.Contrast(tint.Text, tint.Chip) >= 4.5);

            var chart = window.GetVisualDescendants().OfType<TreemapControl>().Single(control => control.IsEffectivelyVisible);
            var origin = chart.TranslatePoint(new Point(0, 0), window)!.Value;
            string? hit = null; Point at = default;
            for (double y = 30; y < chart.Bounds.Height - 10 && hit is null; y += 12)
                for (double x = 30; x < chart.Bounds.Width - 10 && hit is null; x += 12)
                    if (chart.KeyAt(new Point(x, y)) is "n:4") { hit = "n:4"; at = new Point(x, y); }
            Assert.Equal("n:4", hit);
            Color Pixel()
            {
                using var image = new RenderTargetBitmap(new PixelSize((int)window.Width, (int)window.Height)); image.Render(window);
                int stride = image.PixelSize.Width * 4; var data = new byte[stride * image.PixelSize.Height];
                var handle = System.Runtime.InteropServices.GCHandle.Alloc(data, System.Runtime.InteropServices.GCHandleType.Pinned);
                try { image.CopyPixels(new PixelRect(image.PixelSize), handle.AddrOfPinnedObject(), data.Length, stride); }
                finally { handle.Free(); }
                var point = origin + at; int offset = (int)point.Y * stride + (int)point.X * 4;
                return Color.FromRgb(data[offset + 2], data[offset + 1], data[offset]);
            }
            var before = Pixel();
            window.MouseMove(origin + at); Frame(window);
            Assert.Equal("n:4", chart.HoverKey);
            var during = Pixel();
            Assert.NotEqual(before, during);
            window.MouseMove(new Point(2, 2)); Frame(window);
            Assert.Null(chart.HoverKey);
            Assert.Equal(before, Pixel());
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
