using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Xml;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.Localization;

namespace FileCat.App.Controls.DiskSpace;

public abstract partial class AnalysisChartControl
{
    internal AnalysisChartControl? CaptureExportView()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_view is not { } view) return null;
        AnalysisChartControl copy = this is SunburstControl ? new SunburstControl() : new TreemapControl();
        copy.SetView(view.Tree, view.Scope, null, [], view.Color); return copy;
    }
    // Run the existing layout on a detached control. Export never changes the live
    // chart's hit targets, pending pointer interaction, or source accounting.
    internal AnalysisChartScene CaptureExportScene(AnalysisReportHeader header, int width, int height, bool redact, AnalysisComparisonChartContext? comparison = null)
    {
        Dispatcher.UIThread.VerifyAccess();
        AnalysisChartScene.ValidateSize(width, height);
        if (_view is not { } view) throw Fault.New<InvalidOperationException>(DiskUsageChartMsg.ChooseCapturedChartFirstText);
        if (view.Tree is IAnalysisComparisonChartData recorded)
        {
            if (comparison is null || comparison != recorded.Context ||
                comparison.Previous.ObservedUtc < comparison.Previous.StartedUtc || comparison.Current.ObservedUtc < comparison.Current.StartedUtc ||
                !Enum.IsDefined(comparison.PreviousCoverage) || !Enum.IsDefined(comparison.CurrentCoverage) || !Enum.IsDefined(comparison.PreviousFreshness) || !Enum.IsDefined(comparison.CurrentFreshness) ||
                comparison.Taint == 0 || (comparison.Taint & ~AnalysisPrivacy.All) != 0 || (comparison.Taint & header.Taint) != header.Taint)
                throw Fault.New<InvalidOperationException>(DiskUsageChartMsg.ComparisonChartCaptionsMustDescribeBothText);
            header = header with { Taint = comparison.Taint, Coverage = comparison.PreviousCoverage == NamespaceCoverage.CompleteUnderPolicy && comparison.CurrentCoverage == NamespaceCoverage.CompleteUnderPolicy
                ? NamespaceCoverage.CompleteUnderPolicy : NamespaceCoverage.Partial };
        }
        else if (comparison is not null) throw Fault.New<InvalidOperationException>(DiskUsageChartMsg.ComparisonCaptionsRequireCapturedComparisonChartText);
        if (view.Tree.Metric != header.Metric || view.Tree.ObservedUtc != header.ObservedUtc)
            throw Fault.New<InvalidOperationException>(DiskUsageChartMsg.ChartCapturedReportDescribeDifferentObservationsText);
        AnalysisChartControl layout = this is SunburstControl ? new SunburstControl() : new TreemapControl();
        layout.SetView(view.Tree, view.Scope, null, [], view.Color);
        int extra = comparison is null ? 0 : 72;
        layout.Arrange(new Rect(0, 0, width - 280, height - 240 - extra - (comparison is null ? 0 : 24)));
        layout._labelLineHeight = 16; layout.SunburstHoleRatio = .32;
        UInt128 total = view.Tree.ScopeValue(view.Scope);
        if (total != AnalysisGroupedChart.Area(header.Totals, header.Metric)) throw Fault.New<InvalidOperationException>(DiskUsageChartMsg.ChartReportDescribeDifferentCapturedScopesText);
        double pixels = layout is SunburstControl ? Math.PI * Math.Min(layout.PlotBounds.Width, layout.PlotBounds.Height) : layout.PlotBounds.Width * layout.PlotBounds.Height;
        var rows = layout.DisplayRows(view.Scope, total, (layout is SunburstControl ? 3 : 24) / Math.Max(1, pixels), 2048);
        var parts = layout.Layout(rows.Where(row => row.Value > 0).ToImmutableArray(), layout.PlotBounds, total);
        layout.SunburstLevels = parts.Length == 0 ? 1 : parts.Max(part => part.Depth) + 1;
        var palette = ThemeManager.Current;
        string ColorText(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        var shapes = ImmutableArray.CreateBuilder<AnalysisChartShape>();
        var texts = ImmutableArray.CreateBuilder<AnalysisChartText>();
        var offset = new Vector(12, 142 + extra);
        string ink = ColorText(AnalysisChartPalette.On(AnalysisChartPalette.Panel(palette), Color.Parse(palette.Text)));
        // A text of FileCat's own; names stand in it as they are shown. The marks that keep values apart would be written out here, so they are left out.
        void Text(LocalizedText value, double x, double y, double available, double size = 13, string? color = null, bool centered = false) =>
            Name(AnalysisNames.Shown(value), x, y, available, size, color, centered);
        void Name(string value, double x, double y, double available, double size = 13, string? color = null, bool centered = false) =>
            texts.Add(new(AnalysisNames.Display(AnalysisChartScene.XmlText(AnalysisNames.Display(value, 512)), 512), new Rect(x, y, Math.Max(1, available), size + 6), color ?? ink, size, centered));
        Text(Fmt.Parts(comparison is null ? DiskUsageChartMsg.FileCatDiskUsageText : DiskUsageChartMsg.FileCatComparisonText, DiskUsageMsg.ChartNameText(Chart)), 20, 16, width - 240, 22);
        if (header.Coverage != NamespaceCoverage.CompleteUnderPolicy) Text(DiskUsageChartMsg.PartialStampText, width - 200, 16, 180, 22);
        Text(Fmt.Parts(DiskUsageChartMsg.PictureMetricText(Enum.IsDefined(header.Metric) ? header.Metric : AnalysisMetric.Files),
            DiskUsageChartMsg.KnownScopeValueText(DiskSpaceViewModel.NumberText(total))), 20, 50, width - 40);
        Text(redact ? DiskUsageChartMsg.PictureScopeOmittedText : DiskUsageWindowMsg.ReviewScopeText(header.ScopeLabel), 20, 74, width - 40);
        if (comparison is null) Text(DiskUsageChartMsg.ObservedUtcText(Utc(header.StartedUtc), Utc(header.ObservedUtc)), 20, 98, width - 40);
        else
        {
            Text(DiskUsageChartMsg.SideObservedUtcText(ComparedCapture.Previous, Utc(comparison.Previous.StartedUtc), Utc(comparison.Previous.ObservedUtc)), 20, 98, width - 40);
            Text(DiskUsageChartMsg.SideObservedUtcText(ComparedCapture.Current, Utc(comparison.Current.StartedUtc), Utc(comparison.Current.ObservedUtc)), 20, 122, width - 40);
            Text(Fmt.Parts(DiskUsageMsg.RecordedAmountsText(comparison.PreviousSide ? ComparedCapture.Previous : ComparedCapture.Current),
                DiskUsageChartMsg.ComparisonBasisText(comparison.Structural ? AnalysisComparisonEvidence.Structural
                    : comparison.Compatibility.VerifiedIdentityContext ? AnalysisComparisonEvidence.CompatibleIdentityAndVersion : AnalysisComparisonEvidence.PathBased),
                comparison.Compatibility.ComparableTotals ? null : DiskUsageChartMsg.LimitedComparisonText), 20, 146, width - 40);
            Text(Fmt.Parts(DiskUsageChartMsg.PreviousCoverageIsText(comparison.PreviousCoverage), DiskUsageChartMsg.CurrentCoverageIsText(comparison.CurrentCoverage)), 20, 170, width - 40);
        }
        bool partial = header.Coverage != NamespaceCoverage.CompleteUnderPolicy;
        Text(partial ? DiskUsageChartMsg.PartialObservationsText : DiskUsageChartMsg.TraversalCompleteText, 20, 121 + extra, width - 40);
        int ordinal = 0;
        foreach (var part in parts)
        {
            var item = layout.Item(part.Key); if (item is null) continue;
            var paint = AnalysisChartPalette.For(AnalysisChartColors.Category(view.Tree, item, view.Color).Key, palette);
            var bounds = part.Bounds.Translate(offset);
            string? path = null;
            if (layout is SunburstControl)
            {
                double radius = Math.Min(bounds.Width, bounds.Height) / 2, ring = layout.SunburstRing;
                double outer = radius * (layout.SunburstHoleRatio + (part.Depth + 1) * ring), inner = radius * (layout.SunburstHoleRatio + part.Depth * ring);
                double sweep = Math.Min(part.Sweep, 2 * Math.PI - .000001), end = part.Start + sweep;
                string Point(double angle, double r) => F(bounds.Center.X + Math.Cos(angle) * r) + " " + F(bounds.Center.Y + Math.Sin(angle) * r);
                string large = sweep > Math.PI ? "1" : "0";
                // l10n: technical (the drawing commands of an SVG path)
                path = $"M {Point(part.Start, outer)} A {F(outer)} {F(outer)} 0 {large} 1 {Point(end, outer)} L {Point(end, inner)} A {F(inner)} {F(inner)} 0 {large} 0 {Point(part.Start, inner)} Z";
            }
            shapes.Add(new(bounds, path, ColorText(paint.Fill), ColorText(paint.Border), item.Synthetic || item.IdentityUnverified > 0));
            string? name = redact ? null : AnalysisNames.Display(item.Name, 90);
            if (redact) ordinal++;
            if (layout is TreemapControl && (!part.Branch || part.Band) && bounds.Width > 72 && bounds.Height >= 30)
            {
                if (name is null) Text(DiskUsageChartMsg.ItemNumberText(ordinal), bounds.X + 7, bounds.Y + 5, bounds.Width - 14, color: ColorText(paint.Text));
                else Name(name, bounds.X + 7, bounds.Y + 5, bounds.Width - 14, color: ColorText(paint.Text));
                if (bounds.Height >= 48) Text(DiskSpaceViewModel.ValueText(item, view.Tree.Metric), bounds.X + 7, bounds.Y + 24, bounds.Width - 14, color: ColorText(paint.Text));
            }
        }
        if (parts.Length == 0) Text(DiskUsageChartMsg.NoPositiveChartAreaText, 28, 172 + extra, width - 320);
        if (layout is SunburstControl)
        {
            var center = layout.PlotBounds.Center + offset;
            double holeRadius = Math.Min(layout.PlotBounds.Width, layout.PlotBounds.Height) * layout.SunburstHoleRatio / 2;
            // Keep both lines inside a square inscribed in the hole, including
            // minimum-size comparison exports with their additional captions.
            double captionWidth = Math.Min(136, Math.Max(1, (holeRadius - 2) * Math.Sqrt(2)));
            if (redact) Text(DiskUsageChartMsg.CapturedScopeText, center.X - captionWidth / 2, center.Y - 20, captionWidth, centered: true);
            else Name(AnalysisNames.Display(view.Tree.NameOf(view.Scope), 24), center.X - captionWidth / 2, center.Y - 20, captionWidth, centered: true);
            Text(DiskSpaceViewModel.NumberText(total), center.X - captionWidth / 2, center.Y + 2, captionWidth, centered: true);
        }
        Text(Fmt.LabelValue(DiskUsageChartMsg.ColorsLabelText, AnalysisChartColors.Title(view.Color)), width - 250, 154 + extra, 230, 14);
        int legendRow = 0;
        foreach (var category in AnalysisChartColors.Legend(view.Color))
        {
            double y = 184 + extra + legendRow++ * 25;
            var paint = AnalysisChartPalette.For(category.Key, palette);
            // H-02: as in the window's legend, each entry is a rounded chip in its color, its name on it in the chip's text color.
            var chip = new Rect(width - 250, y - 2, 230, 20);
            shapes.Add(new(chip, AnalysisChartChips.RoundedChip(chip, 10), ColorText(paint.Fill), ColorText(paint.Border), false));
            Text(category.Label, chip.X + 10, chip.Y + 1, chip.Width - 20, 12, ColorText(paint.Text));
        }
        if (comparison is not null) Text(DiskUsageChartMsg.GrowthColorsNoteText, 20, height - 110, width - 40, 12);
        Text(DiskUsageChartMsg.AreasShowKnownMeasuresText, 20, height - 86, width - 40, 12);
        Text(comparison is null ? DiskUsageChartMsg.PictureObservationsText(DiskSpaceViewModel.FreshnessLabel(header.Freshness))
            : DiskUsageChartMsg.PictureObservationsOfBothText(DiskSpaceViewModel.FreshnessLabel(comparison.PreviousFreshness), DiskSpaceViewModel.FreshnessLabel(comparison.CurrentFreshness)),
            20, height - 64, width - 40, 12);
        Text(Fmt.Sentences(redact ? DiskUsageChartMsg.NamesOmittedText : DiskUsageChartMsg.SensitiveNamesIncludedText,
            header.Taint.HasFlag(AnalysisTaint.PrivilegedDerived) ? DiskUsageChartMsg.IncludesPrivilegedObservationsText : null,
            header.Taint.HasFlag(AnalysisTaint.ImportedUnverified) ? DiskUsageChartMsg.ImportedObservationsText : null), 20, height - 42, width - 40, 12);
        return new(width, height, ColorText(AnalysisChartPalette.Panel(palette)), shapes.ToImmutable(), texts.ToImmutable());
    }
    private static string F(double value) => value.ToString("0.########", CultureInfo.InvariantCulture);
    /// <summary>A time of a scan as a saved picture writes it ("2026-05-04 17:20:31Z").</summary>
    [return: Technical]
    private static string Utc(DateTimeOffset time) => time.ToUniversalTime().ToString("u");
}

internal static class AnalysisChartChips
{
    /// <summary>An SVG path for a rectangle with fully rounded ends (radius at most half its height).</summary>
    [return: Technical]
    internal static string RoundedChip(Rect r, double radius)
    {
        double k = Math.Min(radius, Math.Min(r.Width, r.Height) / 2);
        string N(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        return $"M{N(r.X + k)},{N(r.Y)} H{N(r.Right - k)} A{N(k)},{N(k)} 0 0 1 {N(r.Right)},{N(r.Y + k)} V{N(r.Bottom - k)} " +
            $"A{N(k)},{N(k)} 0 0 1 {N(r.Right - k)},{N(r.Bottom)} H{N(r.X + k)} A{N(k)},{N(k)} 0 0 1 {N(r.X)},{N(r.Bottom - k)} V{N(r.Y + k)} " +
            $"A{N(k)},{N(k)} 0 0 1 {N(r.X + k)},{N(r.Y)} Z";
    }
}

internal sealed record AnalysisChartShape(Rect Bounds, string? Path, string Fill, string Border, bool Dashed);
internal sealed record AnalysisChartText(string Value, Rect Bounds, string Color, double Size, bool Centered = false);

/// <summary>Only generated geometry, normalized colors and reviewed display text. No source keys or hidden payload.</summary>
internal sealed record AnalysisChartScene(int Width, int Height, string Background, ImmutableArray<AnalysisChartShape> Shapes, ImmutableArray<AnalysisChartText> Texts)
{
    internal static string XmlText(string value)
    {
        var result = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (XmlConvert.IsXmlChar(c)) result.Append(c);
            else if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            { result.Append(c); result.Append(value[++i]); }
            // l10n: technical (the notation of an escaped character)
            else result.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
        }
        return result.ToString();
    }
    internal static void ValidateSize(int width, int height)
    {
        if (width < 960 || height < 720 || width > 16384 || height > 16384 || (long)width * height > 64_000_000)
            throw Fault.Attach(new ArgumentOutOfRangeException(nameof(width), DiskUsageChartMsg.PictureSizeLimits(960, 720, 16384, 64)),
                DiskUsageChartMsg.PictureSizeLimitsText(960, 720, 16384, 64));
    }
    internal void WriteSvg(Stream output, CancellationToken cancellation)
    {
        // l10n: technical (the address that names the SVG format)
        const string ns = "http://www.w3.org/2000/svg";
        using var xml = XmlWriter.Create(output, new XmlWriterSettings { Encoding = new UTF8Encoding(false, true), CloseOutput = false, CheckCharacters = true });
        void Start([Technical] string name) => xml.WriteStartElement(name, ns);
        void Attr([Technical] string name, [Technical] string value) => xml.WriteAttributeString(name, value);
        string N(double v) => v.ToString("0.########", CultureInfo.InvariantCulture);
        void Box(Rect r) { Attr("x", N(r.X)); Attr("y", N(r.Y)); Attr("width", N(r.Width)); Attr("height", N(r.Height)); }
        Start("svg"); Attr("width", N(Width)); Attr("height", N(Height)); Attr("viewBox", $"0 0 {Width} {Height}");
        Start("rect"); Box(new Rect(0, 0, Width, Height)); Attr("fill", Background); xml.WriteEndElement();
        foreach (var shape in Shapes)
        {
            cancellation.ThrowIfCancellationRequested(); Start(shape.Path is null ? "rect" : "path");
            if (shape.Path is null) Box(shape.Bounds); else Attr("d", shape.Path);
            Attr("fill", shape.Fill); Attr("stroke", shape.Border); Attr("stroke-width", "1");
            if (shape.Dashed) Attr("stroke-dasharray", "3 2"); xml.WriteEndElement();
        }
        for (int i = 0; i < Texts.Length; i++)
        {
            cancellation.ThrowIfCancellationRequested(); var text = Texts[i];
            // l10n: technical (the name of a clip in the picture's code)
            string id = "t" + i.ToString(CultureInfo.InvariantCulture);
            Start("defs"); Start("clipPath"); Attr("id", id); Start("rect"); Box(text.Bounds); xml.WriteEndElement(); xml.WriteEndElement(); xml.WriteEndElement();
            Start("text"); Attr("x", N(text.Centered ? text.Bounds.Center.X : text.Bounds.X)); Attr("y", N(text.Bounds.Y + text.Size)); Attr("font-family", "sans-serif"); Attr("font-size", N(text.Size));
            if (text.Centered) Attr("text-anchor", "middle");
            Attr("fill", text.Color); Attr("clip-path", "url(#" + id + ")"); xml.WriteString(XmlText(text.Value)); xml.WriteEndElement();
        }
        xml.WriteEndElement(); xml.Flush();
    }
}

internal sealed class AnalysisChartCanvas(AnalysisChartScene scene) : Control
{
    public override void Render(DrawingContext context)
    {
        context.FillRectangle(new SolidColorBrush(Color.Parse(scene.Background)), new Rect(0, 0, scene.Width, scene.Height));
        foreach (var shape in scene.Shapes)
        {
            var fill = new SolidColorBrush(Color.Parse(shape.Fill));
            var pen = new Pen(new SolidColorBrush(Color.Parse(shape.Border)), 1, shape.Dashed ? new DashStyle([3, 2], 0) : null);
            if (shape.Path is null) context.DrawRectangle(fill, pen, shape.Bounds); else context.DrawGeometry(fill, pen, Geometry.Parse(shape.Path));
        }
        foreach (var text in scene.Texts)
        {
            var formatted = new FormattedText(text.Value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(FontFamily.Default), text.Size, new SolidColorBrush(Color.Parse(text.Color)))
            { MaxTextWidth = text.Bounds.Width, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis,
                TextAlignment = text.Centered ? TextAlignment.Center : TextAlignment.Left };
            using (context.PushClip(text.Bounds)) context.DrawText(formatted, text.Bounds.TopLeft);
        }
    }
}
