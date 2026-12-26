using System.Collections.Immutable;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.Localization;

namespace FileCat.App.Controls.DiskSpace;

/// <summary>Both chart modes consume the same immutable accounting tree and stable item keys.</summary>
public abstract partial class AnalysisChartControl : Control, ILayoutReportText
{
    protected sealed record Part(string Key, Rect Bounds, double Start = 0, double Sweep = 0, int Depth = 0, bool Branch = false, bool Band = false);
    private sealed record View(IAnalysisChartData Tree, string Scope, string? Focus, ImmutableHashSet<ulong> Marks, AnalysisColorDimension Color);
    private enum Outline { Normal, Marked, Ancestor, Focused }
    private sealed record DrawingStyle(IBrush Fill, IPen Border, string TextColor, IBrush Chip, IBrush Hover, IPen? Inner = null, double Inset = 0);
    private static readonly ImmutableDashStyle UnverifiedBorder = new([3, 2], 0);
    private View? _view, _pending;
    private ImmutableArray<Part> _parts = [];
    private readonly Dictionary<string, AnalysisTreeItem> _displayItems = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Category, Outline Outline, bool Dashed), DrawingStyle> _drawingStyles = new();
    private ThemePalette? _drawingPalette;
    private Size _layoutSize;
    private string? _layoutFontFamily;
    private double _layoutFontSize, _labelLineHeight;
    private double _centerLineHeight;
    protected double SunburstHoleRatio { get; private set; } = .27;
    /// <summary>M-10: the sunburst's rings, as many as levels are drawn (at most four), so a shallow scope fills the chart.</summary>
    protected int SunburstLevels { get; private set; } = 4;
    protected double SunburstRing => (1 - SunburstHoleRatio) / Math.Max(1, SunburstLevels);
    private readonly List<(string Key, string Text, bool Callout, Rect Box)> _drawnLabels = [];
    // Each text drawn, while the layout report asks for them; otherwise null.
    private List<LayoutReportedText>? _reported;

    /// <summary>
    /// The headings are FileCat's words, and so is the name of an entry that FileCat made of several; every other name and
    /// every plain amount is data.
    /// </summary>
    IEnumerable<LayoutReportedText> ILayoutReportText.ReportTexts() => DrawnTexts.Of((context, texts) =>
    {
        _reported = texts;
        try { Render(context); }
        finally { _reported = null; }
    });

    private void Report(string text, FormattedText drawn, Point at, bool isData, bool trimmed = false) =>
        _reported?.Add(new LayoutReportedText(text, new Rect(at, new Size(drawn.Width, drawn.Height)), trimmed, isData));

    /// <summary>The labels drawn on treemap tiles (I-09), sunburst segments and the callouts beside them (M-10 tests).</summary>
    internal IReadOnlyList<(string Key, string Text, bool Callout, Rect Box)> DrawnLabels => _drawnLabels;
    /// <summary>The area the chart draws in.</summary>
    internal Rect PlotArea => PlotBounds;
    private bool _pressed;
    private string? _downKey, _hover;
    private int _clicks;
    public event Action<string, bool, bool>? Activated;
    public event Action<bool>? InteractionChanged;
    /// <summary>Which chart this is: it chooses the name that people read.</summary>
    protected abstract AnalysisComparisonChartMode Chart { get; }
    protected IAnalysisChartData? Tree => _view?.Tree;
    protected string Scope => _view?.Scope ?? AnalysisTree.RootKey;
    protected abstract ImmutableArray<Part> Layout(ImmutableArray<AnalysisTreeItem> rows, Rect bounds, UInt128 total);
    protected abstract bool Contains(Part part, Point point);
    protected abstract void DrawPart(DrawingContext context, Part part, IBrush fill, IPen border);
    /// <summary>Strokes the part's outline <paramref name="inset"/> pixels inside its edge (the lining of a focus or mark ring).</summary>
    protected abstract void DrawOutline(DrawingContext context, Part part, IPen pen, double inset);
    private double ComparisonHeaderHeight => Tree is IAnalysisComparisonChartData ? _labelLineHeight + 6 : 0;
    protected virtual Rect PlotBounds => new(8, 8 + ComparisonHeaderHeight, Math.Max(0, Bounds.Width - 16), Math.Max(0, Bounds.Height - 16 - ComparisonHeaderHeight));
    private static LocalizedText ComparisonHeading(IAnalysisComparisonChartData chart) =>
        Fmt.Parts(DiskUsageMsg.ComparedSideNameText(chart.Previous ? ComparedCapture.Previous : ComparedCapture.Current), DiskSpaceViewModel.MetricTitle(chart.Metric));
    protected double TileLabelHeight => 2 * _labelLineHeight + 12;
    static AnalysisChartControl() => AffectsRender<AnalysisChartControl>(Avalonia.Controls.Documents.TextElement.FontSizeProperty);
    public AnalysisChartControl()
    {
        Focusable = true; MinHeight = 120;
        AttachedToVisualTree += (_, _) => ThemeManager.ThemeChanged += ThemeChanged;
        DetachedFromVisualTree += (_, _) => { ThemeManager.ThemeChanged -= ThemeChanged; StopZoom(); };
        GotFocus += (_, _) => ShowTip(_view?.Focus);
    }
    private void ThemeChanged() => InvalidateVisual();
    public void SetView(IAnalysisChartData tree, string scope, string? focus, ImmutableHashSet<ulong> marks, AnalysisColorDimension color = AnalysisColorDimension.FileType)
    {
        _ = AnalysisChartColors.Title(color);
        var next = new View(tree, scope, focus, marks, color);
        if (_pressed) { _pending = next; return; }
        // I-09: a folder opened from its own tile grows from that tile to the whole chart, briefly, where motion is allowed.
        if (_view is { } shown && shown.Scope != scope)
        {
            if (this is TreemapControl && tree is not IAnalysisComparisonChartData && _parts.FirstOrDefault(part => part.Key == scope) is { } opened &&
                (TransitionsForTests ?? ThemeAnimation.AllowsTransitions))
                StartZoom(opened.Bounds);
            else StopZoom();
        }
        if (_view?.Tree != tree || _view.Scope != scope) { _layoutSize = default; _parts = []; _displayItems.Clear(); _dominant.Clear(); }
        _view = next;
        LocalizedText metric = tree is IAnalysisComparisonChartData comparison ? ComparisonHeading(comparison) : DiskSpaceViewModel.MetricTitle(tree.Metric);
        // Review round 4, L-C: the selected entry by name and amount, as its label or callout shows it, also where the chart
        // has no room to draw either.
        var selected = focus is not null && focus != scope && tree.Items.TryGetValue(focus, out var chosen)
            ? DiskUsageChartMsg.SelectedEntryText(AnalysisNames.Display(chosen.Name), DiskSpaceViewModel.ValueText(chosen, tree.Metric)) : null;
        AutomationProperties.SetName(this, Fmt.Sentences(
            DiskUsageChartMsg.ChartSummaryText(DiskUsageMsg.ChartNameText(Chart), AnalysisNames.Display(tree.NameOf(scope)), metric, ScopeAmount(tree, scope, exact: true)),
            selected, DiskUsageChartMsg.ColorsAndTableText(AnalysisChartColors.Title(color))));
        if (IsFocused) ShowTip(focus); else if (_hover is not null) ShowTip(_hover);
        InvalidateVisual();
    }
    public void Clear() { StopZoom(); _view = _pending = null; _parts = []; _displayItems.Clear(); _dominant.Clear(); _hover = null; ToolTip.SetTip(this, null); InvalidateVisual(); }

    /// <summary>I-09: how long the zoom into an opened folder lasts: long enough to see where it came from, no longer.</summary>
    internal static readonly TimeSpan ZoomDuration = TimeSpan.FromMilliseconds(180);
    private static readonly System.Diagnostics.Stopwatch ZoomWatch = System.Diagnostics.Stopwatch.StartNew();
    private Rect? _zoomFrom;
    private TimeSpan _zoomStart;
    private DispatcherTimer? _zoomTimer;
    /// <summary>The zoom's clock; tests replace it.</summary>
    internal Func<TimeSpan> ZoomClock { get; set; } = () => ZoomWatch.Elapsed;
    /// <summary>Whether transitions play here regardless of the motion preference (tests); null follows the preference.</summary>
    internal bool? TransitionsForTests { get; set; }

    /// <summary>
    /// I-09: where the chart's whole plot is drawn at this moment of a zoom: from the opened folder's tile to the plot, easing
    /// out; null when no zoom plays.
    /// </summary>
    internal Rect? ZoomRect
    {
        get
        {
            if (_zoomFrom is not { } from) return null;
            double t = (ZoomClock() - _zoomStart) / ZoomDuration;
            if (t is < 0 or >= 1) return null;
            double eased = 1 - Math.Pow(1 - t, 3);
            var to = PlotBounds;
            return new Rect(from.X + (to.X - from.X) * eased, from.Y + (to.Y - from.Y) * eased,
                from.Width + (to.Width - from.Width) * eased, from.Height + (to.Height - from.Height) * eased);
        }
    }

    private void StartZoom(Rect from)
    {
        if (from.Width <= 0 || from.Height <= 0) { StopZoom(); return; }
        _zoomFrom = from; _zoomStart = ZoomClock();
        _zoomTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(15), DispatcherPriority.Render, (_, _) =>
        {
            if (ZoomRect is null) StopZoom();
            InvalidateVisual();
        });
        _zoomTimer.Start();
    }

    private void StopZoom()
    {
        _zoomFrom = null;
        _zoomTimer?.Stop();
    }

    /// <summary>The drawing transform of a zoom's current frame: the plot mapped onto <see cref="ZoomRect"/>.</summary>
    private Matrix ZoomTransform()
    {
        var plot = PlotBounds;
        if (ZoomRect is not { } shown || plot.Width <= 0 || plot.Height <= 0) return Matrix.Identity;
        return Matrix.CreateTranslation(-plot.X, -plot.Y) * Matrix.CreateScale(shown.Width / plot.Width, shown.Height / plot.Height) *
            Matrix.CreateTranslation(shown.X, shown.Y);
    }
    /// <summary>
    /// H-02: each folder tile's dominant file family, kept with the layout it tints. Review round 1, #8: it was found anew on
    /// every repaint (hover, focus, refresh), through ChildrenOf on the UI thread, which sorts a folder unless cached.
    /// </summary>
    private readonly Dictionary<string, string?> _dominant = new(StringComparer.Ordinal);
    protected ImmutableArray<AnalysisTreeItem> DisplayRows(string parent, UInt128 total, double minimumRatio, int limit)
    {
        if (Tree is null || total == 0 || limit < 2) return [];
        var all = Tree.ChildrenOf(parent);
        int known = 0;
        while (known < all.Length && all[known].Value > 0) known++;
        int take = 0;
        while (take < known && take < limit - 1 && (take == 0 || (double)all[take].Value / (double)total >= minimumRatio)) take++;
        if (take == known) return all.Take(take).ToImmutableArray();
        var result = all.Take(take).ToImmutableArray();
        var other = OtherItem(AnalysisTree.OtherKey(parent, take), parent, all.Skip(take));
        if (other.Value == 0) return result;
        _displayItems[other.Key] = other; return result.Add(other);
    }

    /// <summary>
    /// The "Other small items" bucket of the entries too small to draw apart: their sums under one key. The inspector shows the
    /// same item for a focused bucket (L-09).
    /// </summary>
    internal static AnalysisTreeItem OtherItem(string key, string parent, IEnumerable<AnalysisTreeItem> rest)
    {
        UInt128 sum = 0, logical = 0, unverified = 0; ulong files = 0; bool unknown = false, logicalUnknown = false;
        var changes = new HashSet<AnalysisChange?>();
        foreach (var item in rest)
        {
            sum = checked(sum + item.Value); unverified = checked(unverified + item.IdentityUnverified); logical = checked(logical + item.LogicalSize);
            files = checked(files + item.Files); unknown |= item.Unknown; logicalUnknown |= item.LogicalUnknown;
            if (changes.Count < 2) changes.Add(item.ComparisonChange);
        }
        return new AnalysisTreeItem(key, parent, DiskUsageMsg.OtherSmallItemsText, null, AnalysisKind.Special, true, true, sum, logical, files, unknown, false, "other", [], [])
            { IdentityUnverified = unverified, LogicalUnknown = logicalUnknown, ComparisonChange = changes.Count == 1 ? changes.First() : AnalysisChange.Unknown };
    }
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var p = ThemeManager.Current;
        if (!ReferenceEquals(_drawingPalette, p))
        {
            _drawingPalette = p;
            _drawingStyles.Clear();
        }
        context.FillRectangle(new SolidColorBrush(AnalysisChartPalette.Panel(p)), new Rect(Bounds.Size));
        if (_view is null) { Text(context, DiskUsageChartMsg.StartAnalysis, new(16, 20), p.TextMuted, Bounds.Width - 32); return; }
        // I-09: during a zoom the whole drawing is mapped from the plot onto the growing tile (identity otherwise).
        using var zoomed = context.PushTransform(ZoomTransform());
        var tree = _view.Tree;
        string family = p.FontFamily ?? FontFamily.Default.Name;
        double fontSize = GetValue(Avalonia.Controls.Documents.TextElement.FontSizeProperty);
        if (!_pressed && (_layoutSize != Bounds.Size || _layoutFontFamily != family || _layoutFontSize != fontSize))
        {
            _layoutFontFamily = family; _layoutFontSize = fontSize;
            // l10n: technical (two letters that measure the height of a line)
            _labelLineHeight = Format("Ag", p.Text).Height;
            if (this is SunburstControl)
            {
                var title = Format(AnalysisNames.Display(tree.NameOf(Scope), 24), p.Text);
                var amount = Format(CenterAmount(tree), p.TextMuted);
                _centerLineHeight = Math.Max(title.Height, amount.Height);
                double radius = Math.Min(PlotBounds.Width, PlotBounds.Height) / 2;
                double halfWidth = Math.Max(title.Width, amount.Width) / 2 + 6;
                double halfHeight = _centerLineHeight + 2;
                double needed = Math.Sqrt(halfWidth * halfWidth + halfHeight * halfHeight) + 6;
                SunburstHoleRatio = radius <= 0 ? .65 : Math.Clamp(needed / radius, .27, .65);
            }
            _displayItems.Clear(); _dominant.Clear();
            UInt128 total = tree.ScopeValue(Scope);
            double pixels = this is SunburstControl ? Math.PI * Math.Min(PlotBounds.Width, PlotBounds.Height) : PlotBounds.Width * PlotBounds.Height;
            var rows = DisplayRows(Scope, total, (this is SunburstControl ? 3 : 24) / Math.Max(1, pixels), 2048);
            _parts = Layout(rows.Where(r => r.Value > 0).ToImmutableArray(), PlotBounds, total);
            SunburstLevels = _parts.Length == 0 ? 1 : _parts.Max(part => part.Depth) + 1;
            _layoutSize = Bounds.Size;
        }
        if (tree is IAnalysisComparisonChartData comparisonChart)
            Text(context, ComparisonHeading(comparisonChart), new(8, 6), p.Text, Bounds.Width - 16);
        var focus = _view.Focus;
        var ancestors = FocusAncestors(tree, focus);
        DrawingStyle? hovered = null; Part? hoveredPart = null;
        DrawnFocus = null;
        _drawnLabels.Clear();
        foreach (var part in _parts)
        {
            var item = Item(part.Key);
            if (item is null) continue;
            bool focused = focus == part.Key, marked = item.NodeId is { } id && _view.Marks.Contains(id);
            if (focused) DrawnFocus = part.Key;
            bool ancestor = ancestors?.Contains(part.Key) == true;
            var outline = focused ? Outline.Focused : ancestor ? Outline.Ancestor : marked ? Outline.Marked : Outline.Normal;
            string category = AnalysisChartColors.Category(tree, item, _view.Color).Key;
            // H-02: a folder of file types is tinted by the kind of file that fills most of it.
            if (category == "folder" && item.Kind == AnalysisKind.Directory && DominantFamily(tree, item.Key, _dominant, 0) is { } content)
                category = AnalysisChartPalette.TintPrefix + content;
            var style = Style(category, outline, item.Synthetic || item.IdentityUnverified > 0, p);
            DrawPart(context, part, style.Fill, style.Border);
            if (style.Inner is { } lining) DrawOutline(context, part, lining, style.Inset);
            if (_hover == part.Key) { hovered = style; hoveredPart = part; }
            // M-06: a folder framed by a thin outline leaves its label to its contents.
            if (this is TreemapControl && (!part.Branch || part.Band) && part.Bounds.Width > Math.Max(72, 4 * _layoutFontSize) && part.Bounds.Height >= _labelLineHeight + 10)
            {
                var label = new Rect(part.Bounds.Position, new Size(part.Bounds.Width, Math.Min(part.Bounds.Height, TileLabelHeight)));
                using (context.PushClip(label.Deflate(4)))
                {
                    // Labels sit on a chip of the tile's own color, a step darker or lighter, so they keep 4.5:1.
                    string text = (marked ? "✓ " : "") + AnalysisNames.Display(item.Name, 90);
                    var name = Label(text, style.TextColor, part.Bounds.Width - 14);
                    Chip(context, style.Chip, part.Bounds.TopLeft + new Vector(7, 5), name.Width, name.Height);
                    context.DrawText(name, part.Bounds.TopLeft + new Vector(7, 5));
                    if (_reported is not null)
                        Report(text, name, part.Bounds.TopLeft + new Vector(7, 5), !item.Synthetic, Format(text, style.TextColor).Width > part.Bounds.Width - 14);
                    string shownAmount = "";
                    if (part.Bounds.Height >= TileLabelHeight)
                    {
                        string value = DiskSpaceViewModel.ValueText(item, tree.Metric);
                        var amount = Format(value, style.TextColor);
                        if (amount.Width <= part.Bounds.Width - 14)
                        {
                            Chip(context, style.Chip, part.Bounds.TopLeft + new Vector(7, 6 + _labelLineHeight), amount.Width, amount.Height);
                            context.DrawText(amount, part.Bounds.TopLeft + new Vector(7, 6 + _labelLineHeight));
                            if (_reported is not null) Report(value, amount, part.Bounds.TopLeft + new Vector(7, 6 + _labelLineHeight), DiskSpaceViewModel.IsAmountPlain(item, tree.Metric));
                            shownAmount = " · " + value;
                        }
                    }
                    // I-09 tests: the tile's label as drawn; its name's box, which an ellipsis keeps inside a narrow tile.
                    _drawnLabels.Add((part.Key, text + shownAmount, false, new Rect(part.Bounds.TopLeft + new Vector(7, 5), new Size(name.Width, name.Height))));
                }
            }
        }
        // H-02: the entry under the pointer lights up, so the tooltip's subject is plain.
        if (hovered is not null && hoveredPart is not null) DrawPart(context, hoveredPart, hovered.Hover, HoverPen(p));
        if (_parts.Length == 0) Text(context, DiskUsageChartMsg.EntriesRemainInTable, new(16, PlotBounds.Top + 14), p.TextMuted, Bounds.Width - 32);
        if (this is SunburstControl) DrawSegmentLabels(context, tree, focus, p);
        if (this is SunburstControl)
        {
            string title = AnalysisNames.Display(tree.NameOf(Scope), 24);
            var center = PlotBounds.Center;
            double radius = Math.Min(PlotBounds.Width, PlotBounds.Height) / 2 * SunburstHoleRatio;
            double halfHeight = _centerLineHeight + 2;
            double width = 2 * Math.Sqrt(Math.Max(0, radius * radius - halfHeight * halfHeight)) - 12;
            if (width >= 20)
            {
                var label = new Rect(center.X - width / 2, center.Y - halfHeight, width, 2 * halfHeight);
                using (context.PushClip(label))
                {
                    Text(context, title, label.TopLeft, p.Text, width, isData: true);
                    string value = CenterAmount(tree);
                    var amount = Format(value, p.TextMuted);
                    if (amount.Width <= width)
                    {
                        context.DrawText(amount, new(label.X, center.Y + 2));
                        if (_reported is not null) Report(value, amount, new(label.X, center.Y + 2), IsScopeAmountPlain(tree, Scope));
                    }
                }
            }
        }
    }
    /// <summary>
    /// M-10: a segment spanning at least 15° shows its name and size inside its ring, on a chip in its own color. Review
    /// round 2, M2: the label stands upright, so it goes where it fits: at the segment's middle, else at the angle nearest
    /// 12 or 6 o'clock, where it runs along the ring, else with its name shortened by an ellipsis. A segment where even
    /// that does not fit gets a callout, as the focused segment does when it has no label; review round 3, L1: callouts
    /// stand beside the rings, never over them or over each other (<see cref="DrawCallouts"/>).
    /// </summary>
    private void DrawSegmentLabels(DrawingContext context, IAnalysisChartData tree, string? focus, ThemePalette palette)
    {
        var center = PlotBounds.Center; double radius = Math.Min(PlotBounds.Width, PlotBounds.Height) / 2;
        Part? focusedPart = null; bool focusedLabelled = false;
        var drawn = new List<Rect>(); var callouts = new List<Part>();
        foreach (var part in _parts)
        {
            var item = Item(part.Key); if (item is null) continue;
            if (part.Key == focus) focusedPart = part;
            if (part.Sweep < Math.PI / 12) continue;
            double inner = radius * (SunburstHoleRatio + part.Depth * SunburstRing), outer = radius * (SunburstHoleRatio + (part.Depth + 1) * SunburstRing);
            var style = Style(AnalysisChartColors.Category(tree, item, _view!.Color).Key, Outline.Normal, false, palette);
            string text = AnalysisNames.Display(item.Name, 40), value = DiskSpaceViewModel.ValueText(item, tree.Metric);
            var name = Format(text, style.TextColor);
            var amount = Format(value, style.TextColor);
            double height = name.Height + amount.Height, shortest = Math.Min(name.Width, Format(ShortName(text), style.TextColor).Width);
            if (PlaceSegmentLabel(center, inner, outer, part.Start, part.Sweep, name.Width, shortest, amount.Width, height) is not { } place)
            { callouts.Add(part); continue; }
            var shown = place.NameWidth < name.Width ? Label(text, style.TextColor, place.NameWidth) : name;
            double width = Math.Max(place.NameWidth, amount.Width);
            Chip(context, style.Chip, place.At, width, height);
            context.DrawText(shown, place.At); context.DrawText(amount, place.At + new Vector(0, name.Height));
            if (_reported is not null)
            {
                Report(text, shown, place.At, !item.Synthetic, place.NameWidth < name.Width);
                Report(value, amount, place.At + new Vector(0, name.Height), DiskSpaceViewModel.IsAmountPlain(item, tree.Metric));
            }
            var chip = ChipBounds(place.At, width, height);
            drawn.Add(chip);
            _drawnLabels.Add((part.Key, text + " · " + value, false, chip));
            if (part.Key == focus) focusedLabelled = true;
        }
        if (focusedPart is not null && !focusedLabelled && !callouts.Contains(focusedPart)) callouts.Add(focusedPart);
        DrawCallouts(context, tree, callouts, focus, palette, center, radius, drawn);
    }

    /// <summary>The first three characters of a name and an ellipsis: the least of a shortened name worth showing.</summary>
    private static string ShortName(string text)
    {
        var elements = System.Globalization.StringInfo.GetTextElementEnumerator(text);
        int count = 0, length = 0;
        while (count < 3 && elements.MoveNext()) { count++; length = elements.ElementIndex + ((string)elements.Current).Length; }
        return length >= text.Length ? text : text[..length] + "…";
    }

    /// <summary>
    /// Review round 2, M2: where a segment's upright label (its name over its amount) lies inside the segment. Its middle
    /// first; then angles across the segment, nearest 12 or 6 o'clock first, where the label runs along the ring; then the
    /// widest name, shortened by an ellipsis but never below <paramref name="shortest"/>, at any of those angles. Null when
    /// none fits.
    /// </summary>
    internal static (Point At, double NameWidth)? PlaceSegmentLabel(Point center, double inner, double outer, double start, double sweep,
        double nameWidth, double shortest, double amountWidth, double height)
    {
        double middle = (inner + outer) / 2, mid = start + sweep / 2;
        Point At(double angle, double width) => center + new Vector(Math.Cos(angle) * middle, Math.Sin(angle) * middle) - new Vector(width / 2, height / 2);
        bool Fits(double angle, double name)
        {
            double width = Math.Max(name, amountWidth);
            return BoxInWedge(ChipBounds(At(angle, width), width, height).Inflate(1), center, inner, outer, start, sweep);
        }
        const int Steps = 48;
        double[] angles = [mid, .. Enumerable.Range(0, Steps + 1).Select(step => start + sweep * step / Steps)
            .OrderBy(angle => Math.Round(Math.Abs(Math.Cos(angle)), 3)).ThenBy(angle => Math.Abs(angle - mid))];
        foreach (double angle in angles)
            if (Fits(angle, nameWidth)) return (At(angle, Math.Max(nameWidth, amountWidth)), nameWidth);
        (double Angle, double Name)? best = null;
        foreach (double angle in angles)
        {
            if (!Fits(angle, shortest)) continue;
            double low = shortest, high = nameWidth;
            for (int step = 0; step < 12; step++) { double width = (low + high) / 2; if (Fits(angle, width)) low = width; else high = width; }
            if (best is not { } current || low > current.Name + .5) best = (angle, low);
        }
        return best is { } chosen ? (At(chosen.Angle, Math.Max(chosen.Name, amountWidth)), chosen.Name) : null;
    }

    /// <summary>A segment's callout: its name and size, the angle through its middle and the height its leader leaves the rings at.</summary>
    private sealed record Callout(Part Part, string Name, string Value, double Mid, double NameWidth, double ShortWidth, double ValueWidth,
        double Height, double ExitY, bool Focused);
    /// <summary>How far outside the rings a callout's leader turns towards it, and how far out the callout starts.</summary>
    private const double CalloutExit = 4, CalloutGap = 10;
    /// <summary>The space kept between two callouts, and between a callout and the chart's vertical middle line.</summary>
    private const double CalloutSpacing = 2;

    /// <summary>
    /// Review round 3, L1: the callouts, in a column on each side of the rings, never over the rings or over each other. A
    /// callout goes on its segment's side, at its segment's height as far as the column allows: beside the rings where the
    /// plot leaves room, in its corners where it does not (<see cref="CalloutColumn"/>). Its leader runs from a dot in the
    /// segment's middle out along the segment's angle, then to the callout; within a column the callouts keep their
    /// segments' order, so leaders do not cross. When a column cannot hold them all, the focused segment's callout comes
    /// first, then the widest segments'; the rest keep their names in their tooltips and the table. A focused segment that
    /// finds no room beside the rings gets its callout just outside its ring, clear of every label (<see cref="DrawFocusedCallout"/>).
    /// </summary>
    private void DrawCallouts(DrawingContext context, IAnalysisChartData tree, List<Part> parts, string? focus, ThemePalette palette, Point center,
        double radius, List<Rect> drawn)
    {
        if (parts.Count == 0) return;
        string color = AnalysisChartPalette.On(AnalysisChartPalette.Panel(palette), Color.Parse(palette.Text)).ToString();
        var callouts = new List<Callout>();
        foreach (var part in parts)
        {
            if (Item(part.Key) is not { } item) continue;
            string name = AnalysisNames.Display(item.Name, 40), value = " · " + DiskSpaceViewModel.ValueText(item, tree.Metric);
            var amount = Format(value, color);
            double mid = part.Start + part.Sweep / 2;
            callouts.Add(new(part, name, value, mid, Format(name, color).Width, Format(ShortName(name), color).Width, amount.Width, amount.Height + 2,
                center.Y + Math.Sin(mid) * (radius + CalloutExit), part.Key == focus));
        }
        var placed = new List<(Callout Callout, string Name, Rect Box)>();
        placed.AddRange(CalloutColumn(callouts.Where(callout => Math.Cos(callout.Mid) >= 0).ToList(), true, center, radius, color));
        placed.AddRange(CalloutColumn(callouts.Where(callout => Math.Cos(callout.Mid) < 0).ToList(), false, center, radius, color));
        var pen = HoverPen(palette); var chip = new ImmutableSolidColorBrush(AnalysisChartPalette.Panel(palette));
        foreach (var (callout, name, box) in placed)
        {
            var direction = new Vector(Math.Cos(callout.Mid), Math.Sin(callout.Mid));
            var anchor = center + direction * radius * (SunburstHoleRatio + (callout.Part.Depth + .5) * SunburstRing);
            var exit = center + direction * (radius + CalloutExit);
            // To the nearest point of the callout: its near side beside the rings, its lower or upper side in a corner.
            var end = new Point(Math.Clamp(exit.X, box.Left + 3, Math.Max(box.Left + 3, box.Right - 3)), Math.Clamp(exit.Y, box.Top + 3, Math.Max(box.Top + 3, box.Bottom - 3)));
            context.DrawEllipse(pen.Brush, null, anchor, 2.5, 2.5);
            context.DrawLine(pen, anchor, exit); context.DrawLine(pen, exit, end);
            DrawCalloutText(context, callout, name, color, chip, box);
            drawn.Add(box);
        }
        if (callouts.FirstOrDefault(callout => callout.Focused) is { } focused && !placed.Any(entry => entry.Callout.Focused))
            DrawFocusedCallout(context, focused, color, chip, pen, center, radius, drawn);
    }

    /// <summary>
    /// Review round 3, L1: where the callouts of one side of the rings go. A column of them, each as wide as its name and
    /// size or, with its name shortened, at least as wide as the first three characters of the name and the size. The
    /// column keeps <see cref="CalloutGap"/> clear of the rings, so where the plot leaves too little room beside them, only
    /// its parts above and below the rings' widest point remain. The callouts keep their segments' order and move apart
    /// just enough not to touch; a part of the column holds as many as fit its height: the focused one, then the widest.
    /// </summary>
    private List<(Callout Callout, string Name, Rect Box)> CalloutColumn(List<Callout> callouts, bool right, Point center, double radius, string color)
    {
        var result = new List<(Callout Callout, string Name, Rect Box)>();
        if (callouts.Count == 0) return result;
        double height = callouts.Max(callout => callout.Height), clearance = radius + CalloutGap;
        double room = right ? PlotBounds.Right - center.X : center.X - PlotBounds.Left;
        double reach = room - callouts.Max(callout => callout.ShortWidth + callout.ValueWidth + 6);
        if (reach <= CalloutSpacing) return result;
        // The heights where even the narrowest callout clears the rings: all of them, or those above and below a band.
        var parts = new List<(double Top, double Bottom)>();
        if (reach >= clearance) parts.Add((PlotBounds.Top, PlotBounds.Bottom));
        else
        {
            double band = Math.Sqrt(clearance * clearance - reach * reach);
            parts.Add((PlotBounds.Top, center.Y - band)); parts.Add((center.Y + band, PlotBounds.Bottom));
        }
        foreach (var (top, bottom) in parts)
        {
            int capacity = (int)Math.Floor((bottom - top + CalloutSpacing) / (height + CalloutSpacing));
            if (capacity <= 0) continue;
            var kept = callouts.Where(callout => parts.Count == 1 || callout.ExitY < center.Y == top < center.Y)
                .OrderByDescending(callout => callout.Focused).ThenByDescending(callout => callout.Part.Sweep).Take(capacity)
                .OrderBy(callout => callout.ExitY).ToList();
            // Each at its leader's height, then pushed down below the one above it, then up above the one below it.
            var tops = new double[kept.Count];
            for (int index = 0; index < kept.Count; index++)
                tops[index] = Math.Max(Math.Clamp(kept[index].ExitY - height / 2, top, bottom - height), index == 0 ? top : tops[index - 1] + height + CalloutSpacing);
            for (int index = kept.Count - 1; index >= 0; index--)
                tops[index] = Math.Min(tops[index], index == kept.Count - 1 ? bottom - height : tops[index + 1] - height - CalloutSpacing);
            for (int index = 0; index < kept.Count; index++)
            {
                double y = tops[index], dy = y > center.Y ? y - center.Y : y + height < center.Y ? center.Y - y - height : 0;
                double offset = Math.Max(CalloutSpacing, Math.Sqrt(Math.Max(0, clearance * clearance - dy * dy)));
                var callout = kept[index];
                string name = ShortenedName(callout, color, room - offset);
                double width = (name == callout.Name ? callout.NameWidth : Format(name, color).Width) + callout.ValueWidth + 6;
                result.Add((callout, name, new Rect(right ? center.X + offset : center.X - offset - width, y, width, height)));
            }
        }
        return result;
    }

    /// <summary>
    /// A callout's name, shortened by an ellipsis where the callout, its size included, would be wider than
    /// <paramref name="width"/>; never below its first three characters.
    /// </summary>
    private string ShortenedName(Callout callout, string color, double width)
    {
        double room = width - 6 - callout.ValueWidth;
        if (callout.NameWidth <= room) return callout.Name;
        var starts = StringInfo.ParseCombiningCharacters(callout.Name);
        int low = Math.Min(3, starts.Length), high = starts.Length - 1;
        while (low < high)
        {
            int count = (low + high + 1) / 2;
            if (Format(callout.Name[..starts[count]] + "…", color).Width <= room) low = count; else high = count - 1;
        }
        return low >= starts.Length ? callout.Name : callout.Name[..starts[low]] + "…";
    }

    /// <summary>A callout's chip, and on it its name, shortened or not, and its size.</summary>
    private void DrawCalloutText(DrawingContext context, Callout callout, string name, string color, IBrush chip, Rect box)
    {
        context.DrawRectangle(chip, null, new RoundedRect(box, 3));
        var label = Format(name + callout.Value, color);
        context.DrawText(label, new Point(box.Left + 3, box.Top + 1));
        if (_reported is not null)
            Report(callout.Name + callout.Value, label, new Point(box.Left + 3, box.Top + 1), Item(callout.Part.Key)?.Synthetic != true, name != callout.Name);
        _drawnLabels.Add((callout.Part.Key, name + callout.Value, true, box));
    }

    /// <summary>
    /// The focused segment's callout where no column beside the rings has room for it: just outside its ring, moved a
    /// callout's height at a time, away from the chart's middle first, until it clears the labels, the other callouts and the
    /// chart's centre. Review round 4, L-C: it may move as far as the plot's top or bottom edge, which the centre (at most
    /// .65 of the radius) leaves free where the plot is at least six callouts high. Where even those are taken, in a smaller
    /// chart or by labels, there is no callout. No status names the segment then, and the inspector may be out of view; the
    /// chart's accessible name names the selected entry and its amount (<see cref="SetView"/>), and the tooltip names the
    /// entry under the pointer.
    /// </summary>
    private void DrawFocusedCallout(DrawingContext context, Callout callout, string color, IBrush chip, IPen pen, Point center, double radius, List<Rect> drawn)
    {
        double edge = radius * (SunburstHoleRatio + (callout.Part.Depth + 1) * SunburstRing), hole = radius * SunburstHoleRatio;
        var direction = new Vector(Math.Cos(callout.Mid), Math.Sin(callout.Mid));
        Point anchor = center + direction * radius * (SunburstHoleRatio + (callout.Part.Depth + .5) * SunburstRing), to = center + direction * (edge + 14);
        string name = ShortenedName(callout, color, PlotBounds.Width);
        double width = (name == callout.Name ? callout.NameWidth : Format(name, color).Width) + callout.ValueWidth + 6, height = callout.Height;
        double x = Math.Clamp(direction.X >= 0 ? to.X : to.X - width, PlotBounds.Left, Math.Max(PlotBounds.Left, PlotBounds.Right - width));
        double y = to.Y - height / 2, bottom = Math.Max(PlotBounds.Top, PlotBounds.Bottom - height), away = direction.Y >= 0 ? 1 : -1;
        var centre = new Rect(center.X - hole, center.Y - hole, 2 * hole, 2 * hole);
        int shifts = (int)Math.Ceiling(PlotBounds.Height / (height + 4)) + 1;
        foreach (int shift in Enumerable.Range(0, 2 * shifts + 1).Select(step => (step + 1) / 2 * (step % 2 == 1 ? 1 : -1)))
        {
            var box = new Rect(x, Math.Clamp(y + away * shift * (height + 4), PlotBounds.Top, bottom), width, height);
            if (box.Intersects(centre) || drawn.Any(placed => placed.Intersects(box))) continue;
            context.DrawEllipse(pen.Brush, null, anchor, 2.5, 2.5);
            context.DrawLine(pen, anchor, to);
            if (!box.Contains(to)) context.DrawLine(pen, to, new Point(Math.Clamp(to.X, box.Left, box.Right), Math.Clamp(to.Y, box.Top, box.Bottom)));
            DrawCalloutText(context, callout, name, color, chip, box);
            drawn.Add(box);
            return;
        }
    }
    private DrawingStyle Style(string category, Outline outline, bool dashed, ThemePalette palette)
    {
        var key = (category, outline, dashed);
        if (_drawingStyles.TryGetValue(key, out var style)) return style;
        var paint = category.StartsWith(AnalysisChartPalette.TintPrefix, StringComparison.Ordinal)
            ? AnalysisChartPalette.Tint(category[AnalysisChartPalette.TintPrefix.Length..], palette) : AnalysisChartPalette.For(category, palette);
        var (color, width) = outline switch
        {
            Outline.Focused => (paint.Focus, 3),
            Outline.Ancestor => (paint.Focus, 2),
            Outline.Marked => (paint.Mark, 2),
            _ => (paint.Border, 1)
        };
        // H-02: full-strength fills with a cushion: lighter toward the top left, darker toward the bottom right.
        var fill = new ImmutableLinearGradientBrush(
            [new ImmutableGradientStop(0, paint.Light), new ImmutableGradientStop(.45, paint.Fill), new ImmutableGradientStop(1, paint.Shade)],
            startPoint: new RelativePoint(0, 0, RelativeUnit.Relative), endPoint: new RelativePoint(1, 1, RelativeUnit.Relative));
        var hover = new ImmutableSolidColorBrush(paint.Text, .16);
        // A focus or mark ring stands out from the panel; its lining, the tile's edge color, from the fill.
        IPen? lining = outline == Outline.Normal ? null : new ImmutablePen(new ImmutableSolidColorBrush(paint.Border), 1);
        style = new(fill, new ImmutablePen(new ImmutableSolidColorBrush(color), width, dashed ? UnverifiedBorder : null), paint.Text.ToString(),
            new ImmutableSolidColorBrush(paint.Chip), hover, lining, width / 2.0 + 1);
        _drawingStyles.Add(key, style);
        return style;
    }

    private static IPen HoverPen(ThemePalette palette) => new ImmutablePen(new ImmutableSolidColorBrush(
        AnalysisChartPalette.On(AnalysisChartPalette.Panel(palette), Color.Parse(palette.FocusBorder))), 2);

    private FormattedText Label(string text, string color, double width)
    {
        var formatted = Format(text, color);
        formatted.MaxTextWidth = Math.Max(1, width); formatted.MaxLineCount = 1; formatted.Trimming = TextTrimming.CharacterEllipsis;
        return formatted;
    }

    private static void Chip(DrawingContext context, IBrush chip, Point at, double width, double height) =>
        context.DrawRectangle(chip, null, new RoundedRect(ChipBounds(at, width, height), 3));
    /// <summary>The chip behind a label of this size drawn at <paramref name="at"/>.</summary>
    private static Rect ChipBounds(Point at, double width, double height) => new(at.X - 3, at.Y - 1, width + 6, height + 2);

    /// <summary>
    /// Whether an upright box lies inside a ring segment around <paramref name="center"/>: no point of it nearer the centre
    /// than <paramref name="inner"/>, no corner beyond <paramref name="outer"/>, and every corner within the segment's angles
    /// (a box clear of the centre spans less than half a turn as seen from it, and its corners give that span).
    /// </summary>
    internal static bool BoxInWedge(Rect box, Point center, double inner, double outer, double start, double sweep)
    {
        double nearX = Math.Max(Math.Max(box.Left - center.X, 0), center.X - box.Right);
        double nearY = Math.Max(Math.Max(box.Top - center.Y, 0), center.Y - box.Bottom);
        if (Math.Sqrt(nearX * nearX + nearY * nearY) < inner) return false;
        double low = double.MaxValue, high = double.MinValue;
        foreach (var corner in new[] { box.TopLeft, box.TopRight, box.BottomRight, box.BottomLeft })
        {
            var d = corner - center;
            if (Math.Sqrt(d.X * d.X + d.Y * d.Y) > outer) return false;
            double relative = Math.Atan2(d.Y, d.X) - start;
            relative -= 2 * Math.PI * Math.Floor(relative / (2 * Math.PI));
            low = Math.Min(low, relative); high = Math.Max(high, relative);
        }
        // A whole ring holds any box clear of its hole; otherwise corners spread over half a turn or more straddle the start.
        return sweep >= 2 * Math.PI - 1e-9 || high - low < Math.PI && high <= sweep;
    }

    /// <summary>
    /// The file-type family that fills most of a folder by the chart's measure: the largest share of its children, a
    /// child folder counting as its own dominant family. Null when no family holds at least 40%: mixed contents.
    /// </summary>
    internal static string? DominantFamily(IAnalysisChartData tree, string key) => DominantFamily(tree, key, new(StringComparer.Ordinal), 0);
    private static string? DominantFamily(IAnalysisChartData tree, string key, Dictionary<string, string?> known, int depth)
    {
        if (known.TryGetValue(key, out var cached)) return cached;
        var shares = new Dictionary<string, UInt128>(StringComparer.Ordinal); UInt128 total = 0;
        int seen = 0;
        foreach (var child in tree.ChildrenOf(key))
        {
            if (child.Value == 0 || ++seen > 64) break;
            string? family = child.Kind == AnalysisKind.Directory
                ? depth < 3 ? DominantFamily(tree, child.Key, known, depth + 1) : null
                : AnalysisChartColors.Category(tree, child, AnalysisColorDimension.FileType).Key;
            total += child.Value;
            if (family is null or "folder" or "unknown" or "other" or "shared" or "directory-allocation") continue;
            shares[family] = shares.GetValueOrDefault(family) + child.Value;
        }
        string? dominant = null;
        if (total > 0 && shares.Count > 0)
        {
            var best = shares.MaxBy(pair => pair.Value);
            if ((double)best.Value / (double)total >= .4) dominant = best.Key;
        }
        known[key] = dominant;
        return dominant;
    }
    private LocalizedText CenterAmount(IAnalysisChartData tree) => ScopeAmount(tree, Scope, exact: false);
    /// <summary>Whether the rounded <see cref="ScopeAmount"/> is a size alone, without a word.</summary>
    private static bool IsScopeAmountPlain(IAnalysisChartData tree, string scope) =>
        tree.Metric != AnalysisMetric.Files && (tree.ScopeValue(scope) != 0 || tree.Items.GetValueOrDefault(scope)?.Unknown != true);
    internal static LocalizedText ScopeAmount(IAnalysisChartData tree, string scope, bool exact)
    {
        UInt128 value = tree.ScopeValue(scope);
        bool partial = tree.Items.GetValueOrDefault(scope)?.Unknown == true;
        if (tree.Metric == AnalysisMetric.Files)
            return partial && exact ? DiskUsageChartMsg.FilePathsObservedText(DiskSpaceViewModel.Counted(value)) : DiskUsageChartMsg.FilePathsCountText(DiskSpaceViewModel.Counted(value));
        if (partial && value == 0) return DiskUsageMsg.UnknownText;
        var amount = exact ? DiskSpaceViewModel.ExactBytes(value) : DiskSpaceViewModel.Bytes(value);
        return partial && exact ? DiskUsageMsg.KnownAmountText(amount) : amount;
    }
    private AnalysisTreeItem? Item(string key)
    {
        if (_view is null) return null;
        if (_view.Tree.Items.TryGetValue(key, out var item)) return item;
        return _displayItems.GetValueOrDefault(key);
    }
    private static HashSet<string>? FocusAncestors(IAnalysisChartData tree, string? focus)
    {
        if (focus is null || focus == AnalysisTree.RootKey) return null;
        var ancestors = new HashSet<string>(StringComparer.Ordinal);
        for (int depth = 0; depth < 8 && focus != AnalysisTree.RootKey; depth++)
        {
            focus = tree.ParentOf(focus);
            ancestors.Add(focus);
        }
        return ancestors;
    }
    private FormattedText Format(string text, string color)
    {
        var family = new FontFamily(_pressed && _layoutFontFamily is not null ? _layoutFontFamily : ThemeManager.Current.FontFamily ?? FontFamily.Default.Name);
        double size = _pressed && _layoutFontFamily is not null ? _layoutFontSize : GetValue(Avalonia.Controls.Documents.TextElement.FontSizeProperty);
        return new FormattedText(text, Loc.Language.Culture, FlowDirection.LeftToRight, new Typeface(family), size, new SolidColorBrush(Color.Parse(color)));
    }
    protected void Text(DrawingContext context, string text, Point point, string color, double? width = null, bool isData = false)
    {
        var formatted = Format(text, color);
        if (width is { } maximum) { formatted.MaxTextWidth = Math.Max(1, maximum); formatted.MaxLineCount = 1; formatted.Trimming = TextTrimming.CharacterEllipsis; }
        context.DrawText(formatted, point);
        if (_reported is not null) Report(text, formatted, point, isData, width is { } room && Format(text, color).Width > Math.Max(1, room));
    }
    private string? Hit(Point point) => _parts.Reverse().FirstOrDefault(p => Contains(p, point))?.Key;
    /// <summary>The entry drawn at a point of this chart (M-12: a context menu acts on the entry it opened over).</summary>
    internal string? KeyAt(Point point) => Hit(point);
    /// <summary>The tiles or segments drawn, in drawing order, with their entries (M-06 tests what the treemap shows).</summary>
    internal IEnumerable<(AnalysisTreeItem Item, Rect Bounds, bool Branch)> DrawnParts =>
        _parts.Select(part => (Item: Item(part.Key), part.Bounds, part.Branch)).Where(part => part.Item is not null).Select(part => (part.Item!, part.Bounds, part.Branch));
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        Focus(); _pressed = true; _downKey = Hit(e.GetPosition(this)); _clicks = e.ClickCount;
        e.Pointer.Capture(this); InteractionChanged?.Invoke(true); e.Handled = true;
    }
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_pressed) return;
        if (_downKey is { } key && Hit(e.GetPosition(this)) == key)
            Activated?.Invoke(key, (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0, _clicks > 1);
        EndInteraction(); e.Pointer.Capture(null); e.Handled = true;
    }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) { base.OnPointerCaptureLost(e); EndInteraction(); }
    private void EndInteraction()
    {
        if (!_pressed) return; _pressed = false; _downKey = null;
        if (_pending is { } pending) { _pending = null; SetView(pending.Tree, pending.Scope, pending.Focus, pending.Marks, pending.Color); }
        InvalidateVisual();
        InteractionChanged?.Invoke(false);
    }
    protected override void OnPointerMoved(PointerEventArgs e) { base.OnPointerMoved(e); string? key = Hit(e.GetPosition(this)); if (_hover != key) { _hover = key; ShowTip(key); InvalidateVisual(); } }
    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); if (_hover is null) return; _hover = null; InvalidateVisual(); }
    /// <summary>The entry the pointer is over, drawn highlighted (H-02).</summary>
    internal string? HoverKey => _hover;
    /// <summary>I-03: the entry last drawn with the focus outline, the selected table row at whatever depth; null if none.</summary>
    internal string? DrawnFocus { get; private set; }
    private void ShowTip(string? key)
    {
        if (key is null || _view is not { } view || Item(key) is not { } item) { ToolTip.SetTip(this, null); return; }
        var tree = view.Tree;
        var names = new Stack<string>(); string current = item.Key;
        for (int depth = 0; depth < AnalysisLimits.Depth; depth++)
        { names.Push(tree.NameOf(current)); if (current == AnalysisTree.RootKey) break; current = tree.ParentOf(current); }
        UInt128 denominator = tree.ScopeValue(view.Scope);
        var share = item.IsNonFileLeaf || !item.IncludedByPolicy ? DiskUsageChartMsg.NotIncludedInFileMeasuresText
            : denominator == 0 ? DiskUsageChartMsg.UnknownPercentageText : DiskUsageChartMsg.ShareOfScopeText((double)item.Value / (double)denominator);
        long unverified = DiskSpaceViewModel.Counted(item.IdentityUnverified);
        // L-03: the measure in words, as in the table's header.
        var facts = Fmt.Sentences(DiskUsageChartMsg.MeasureIsText(DiskSpaceViewModel.MeasureHeading(tree.Metric), DiskSpaceViewModel.ValueText(item, tree.Metric, true)),
            share, DiskUsageChartMsg.FileSizeIsText(DiskSpaceViewModel.LogicalText(item, true)));
        var more = Fmt.Sentences(unverified == 0 ? null
            : tree.Metric == AnalysisMetric.UniqueFileSize ? DiskUsageChartMsg.UnverifiedBytesExcludedText(unverified) : DiskUsageChartMsg.UnverifiedBytesIncludedText(unverified),
            DiskUsageChartMsg.ColorOfText(AnalysisChartColors.Title(view.Color), AnalysisChartColors.Category(tree, item, view.Color).Label));
        var tip = new RichTip(AnalysisNames.Display(string.Join(" / ", names), 240),
            detail: item.NameEvidence is { } evidence ? Fmt.Lines(facts, Fmt.Sentences(evidence, more)) : Fmt.Sentences(facts, more),
            hints: [DiskSpaceViewModel.EntryExplanation(item) ?? item.ChargeLocation ?? (item.SharedElsewhere ? DiskUsageChartMsg.SharedAllocationIsAttributedText
                : item.Unknown ? DiskUsageChartMsg.CoverageIsIncompleteText : DiskUsageChartMsg.ObservedMetadataText), DiskUsageChartMsg.MoreInInspectorText]) { MaxWidth = 420 };
        ToolTip.SetTip(this, tip); ToolTip.SetShowDelay(this, 450);
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape && ToolTip.GetIsOpen(this)) { ToolTip.SetIsOpen(this, false); e.Handled = true; return; }
        if (_view is null || e.Handled) return;
        bool geometry = _view.Tree is AnalysisIndexedChart or AnalysisIndexedComparisonChartProjection or AnalysisGroupedChart { GeometryProjection: true };
        // M-08: arrows move among the focused entry's siblings, at whatever depth it is drawn; with nothing focused below
        // the scope, among the scope's children.
        string? focus = _view.Focus;
        string level = !geometry && focus is not null && focus != Scope && _view.Tree.Items.ContainsKey(focus) ? _view.Tree.ParentOf(focus) : Scope;
        var keys = geometry ? _parts.Where(part => part.Depth == 0).Select(part => part.Key).Distinct().ToArray()
            : _view.Tree.ChildrenOf(level).Select(row => row.Key).ToArray();
        if (e.Key == Key.Enter)
        {
            string? key = focus ?? keys.FirstOrDefault();
            if (key is not null) Activated?.Invoke(key, false, true); e.Handled = true; return;
        }
        if (keys.Length == 0) return;
        int at = Array.IndexOf(keys, focus);
        string? next = e.Key switch
        {
            Key.Home => keys[0],
            Key.End => keys[^1],
            Key.Left or Key.Right or Key.Up or Key.Down when at < 0 => keys[0],
            // In the treemap an arrow goes to the nearest sibling tile that way; failing one, to the next or previous in order.
            Key.Left or Key.Up => (this is TreemapControl ? Beside(keys, focus!, e.Key) : null) ?? keys[Math.Max(0, at - 1)],
            Key.Right or Key.Down => (this is TreemapControl ? Beside(keys, focus!, e.Key) : null) ?? keys[Math.Min(keys.Length - 1, at + 1)],
            _ => null
        };
        if (next is not null) { Activated?.Invoke(next, false, false); e.Handled = true; }
    }

    /// <summary>The sibling tile nearest the focused one in the arrow's direction, if one is drawn that way.</summary>
    private string? Beside(string[] keys, string focus, Key direction)
    {
        if (_parts.FirstOrDefault(part => part.Key == focus) is not { } from) return null;
        var (dx, dy) = direction switch { Key.Left => (-1, 0), Key.Right => (1, 0), Key.Up => (0, -1), _ => (0, 1) };
        var siblings = new HashSet<string>(keys, StringComparer.Ordinal);
        string? best = null; double bestScore = double.MaxValue;
        foreach (var part in _parts)
        {
            if (part.Key == focus || !siblings.Contains(part.Key)) continue;
            var d = part.Bounds.Center - from.Bounds.Center;
            double along = d.X * dx + d.Y * dy, across = Math.Abs(d.X * dy - d.Y * dx);
            if (along <= 1) continue;
            double score = along + 2 * across;
            if (score < bestScore) { bestScore = score; best = part.Key; }
        }
        return best;
    }
}

public sealed class TreemapControl : AnalysisChartControl
{
    protected override AnalysisComparisonChartMode Chart => AnalysisComparisonChartMode.Treemap;
    /// <summary>M-06: the area threshold. A tile smaller than 4×4 px joins its folder's "Other small items".</summary>
    internal const double MinimumTileSide = 4;
    /// <summary>
    /// M-06: the treemap opens folders down to the files, largest tile first, as long as their contents get tiles of at
    /// least 4×4 px and the leaf budget lasts; depth alone never stops it. A folder roomy enough keeps a band with its
    /// name and amount above its contents; a smaller one frames them with a thin outline.
    /// </summary>
    protected override ImmutableArray<Part> Layout(ImmutableArray<AnalysisTreeItem> rows, Rect bounds, UInt128 total)
    {
        var parts = ImmutableArray.CreateBuilder<Part>();
        var items = new List<AnalysisTreeItem>();
        var open = new PriorityQueue<int, double>();
        void Place(ImmutableArray<AnalysisTreeItem> siblings, Rect container, UInt128 sum, int depth)
        {
            int firstPart = parts.Count;
            void Split(int start, int count, Rect area, UInt128 subtotal)
            {
                if (count == 0 || subtotal == 0) return;
                if (count == 1) { parts.Add(new(siblings[start].Key, area, Depth: depth)); items.Add(siblings[start]); return; }
                int firstCount = 1; UInt128 first = siblings[start].Value;
                while (firstCount < count - 1 && first < subtotal / 2) first = checked(first + siblings[start + firstCount++].Value);
                double ratio = (double)first / (double)subtotal;
                if (area.Width >= area.Height)
                {
                    double w = area.Width * ratio;
                    Split(start, firstCount, new(area.X, area.Y, w, area.Height), first);
                    Split(start + firstCount, count - firstCount, new(area.X + w, area.Y, area.Width - w, area.Height), subtotal - first);
                }
                else
                {
                    double h = area.Height * ratio;
                    Split(start, firstCount, new(area.X, area.Y, area.Width, h), first);
                    Split(start + firstCount, count - firstCount, new(area.X, area.Y + h, area.Width, area.Height - h), subtotal - first);
                }
            }
            Split(0, siblings.Length, container, sum);
            for (int i = firstPart; i < parts.Count; i++)
            {
                var row = items[i]; var area = parts[i].Bounds;
                // Grouped members and aggregated small items stay whole; anything else may hold children.
                if (row.Members.Length > 0 || row.Synthetic || area.Width < 3 * MinimumTileSide || area.Height < 3 * MinimumTileSide) continue;
                open.Enqueue(i, -(area.Width * area.Height));
            }
        }
        Place(rows, bounds, total, 0);
        while (parts.Count < AnalysisLimits.ChartLeaves - 1 && open.TryDequeue(out int index, out _))
        {
            var part = parts[index]; var row = items[index];
            // Keep the folder's measured name/value band visible and hit-testable when it fits.
            bool band = part.Bounds.Width >= 100 && part.Bounds.Height >= TileLabelHeight + 40;
            var inner = band
                ? new Rect(part.Bounds.X + 3, part.Bounds.Y + TileLabelHeight, part.Bounds.Width - 6, part.Bounds.Height - TileLabelHeight - 3)
                : part.Bounds.Deflate(2);
            if (inner.Width < MinimumTileSide || inner.Height < MinimumTileSide) continue;
            // Only the inner surface is subdivided; sibling ratios and charges stay unchanged.
            var children = DisplayRows(row.Key, row.Value, MinimumTileSide * MinimumTileSide / Math.Max(1, inner.Width * inner.Height),
                Math.Min(512, AnalysisLimits.ChartLeaves - parts.Count));
            if (children.Length == 0) continue;
            parts[index] = part with { Branch = true, Band = band };
            Place(children, inner, row.Value, part.Depth + 1);
        }
        return parts.ToImmutable();
    }
    protected override bool Contains(Part part, Point point) => part.Bounds.Contains(point);
    protected override void DrawPart(DrawingContext context, Part part, IBrush fill, IPen border) => context.DrawRectangle(fill, border, part.Bounds.Deflate(.5));
    protected override void DrawOutline(DrawingContext context, Part part, IPen pen, double inset)
    {
        var inner = part.Bounds.Deflate(inset + .5);
        if (inner.Width > 2 && inner.Height > 2) context.DrawRectangle(null, pen, inner);
    }
}

public sealed class SunburstControl : AnalysisChartControl
{
    protected override AnalysisComparisonChartMode Chart => AnalysisComparisonChartMode.Sunburst;
    protected override ImmutableArray<Part> Layout(ImmutableArray<AnalysisTreeItem> rows, Rect bounds, UInt128 total)
    {
        var parts = ImmutableArray.CreateBuilder<Part>();
        void Level(ImmutableArray<AnalysisTreeItem> siblings, UInt128 sum, double start, double arc, int depth)
        {
            int first = parts.Count; double angle = start;
            foreach (var row in siblings)
            {
                double sweep = sum == 0 ? 0 : arc * (double)row.Value / (double)sum;
                parts.Add(new(row.Key, bounds, angle, sweep, depth)); angle += sweep;
            }
            int end = parts.Count;
            for (int i = first; i < end && depth < 3; i++)
            {
                var part = parts[i]; var row = siblings[i - first];
                if (row.Members.Length > 0 || row.Synthetic) continue;
                double length = part.Sweep * Math.Min(bounds.Width, bounds.Height) / 2;
                var children = DisplayRows(row.Key, row.Value, 3 / Math.Max(1, length), Math.Min(512, AnalysisLimits.ChartLeaves - parts.Count));
                if (children.Length > 0) Level(children, row.Value, part.Start, part.Sweep, depth + 1);
            }
        }
        Level(rows, total, -Math.PI / 2, 2 * Math.PI, 0);
        return parts.ToImmutable();
    }
    protected override bool Contains(Part part, Point point)
    {
        var d = point - part.Bounds.Center; double r = Math.Min(part.Bounds.Width, part.Bounds.Height) / 2;
        double distance = Math.Sqrt(d.X * d.X + d.Y * d.Y);
        double ring = SunburstRing;
        if (distance < r * (SunburstHoleRatio + part.Depth * ring) || distance > r * (SunburstHoleRatio + (part.Depth + 1) * ring)) return false;
        double angle = Math.Atan2(d.Y, d.X); while (angle < part.Start) angle += 2 * Math.PI;
        return angle <= part.Start + part.Sweep;
    }
    protected override void DrawPart(DrawingContext context, Part part, IBrush fill, IPen border)
    {
        if (Arc(part, 0) is { } geometry) context.DrawGeometry(fill, border, geometry);
    }
    protected override void DrawOutline(DrawingContext context, Part part, IPen pen, double inset)
    {
        if (Arc(part, inset) is { } geometry) context.DrawGeometry(null, pen, geometry);
    }
    /// <summary>The part's ring segment, <paramref name="inset"/> pixels inside its edges; null when nothing is left.</summary>
    private StreamGeometry? Arc(Part part, double inset)
    {
        double radius = Math.Min(part.Bounds.Width, part.Bounds.Height) / 2;
        double ring = SunburstRing;
        double r = radius * (SunburstHoleRatio + (part.Depth + 1) * ring) - inset, inner = radius * (SunburstHoleRatio + part.Depth * ring) + inset;
        if (r - inner < 1) return null;
        double sweep = Math.Min(part.Sweep, 2 * Math.PI - .000001), start = part.Start;
        if (inset > 0 && sweep < 2 * Math.PI - .001)
        {
            double angle = inset / Math.Max(1, inner);
            if (sweep <= 2 * angle) return null;
            start += angle; sweep -= 2 * angle;
        }
        double end = start + sweep;
        var center = part.Bounds.Center; var geometry = new StreamGeometry();
        Point At(double a, double distance) => center + new Vector(Math.Cos(a) * distance, Math.Sin(a) * distance);
        using (var path = geometry.Open())
        {
            path.BeginFigure(At(start, r), true);
            path.ArcTo(At(end, r), new Size(r, r), 0, sweep > Math.PI, SweepDirection.Clockwise);
            path.LineTo(At(end, inner));
            path.ArcTo(At(start, inner), new Size(inner, inner), 0, sweep > Math.PI, SweepDirection.CounterClockwise);
            path.EndFigure(true);
        }
        return geometry;
    }
}
