using Avalonia;
using Avalonia.Controls;

namespace FileCat.App.Controls;

/// <summary>
/// M-13: a horizontal wrap panel that breaks its lines by each child's reserved width (at least its own), so a reading that
/// grows within its reservation never moves an item to another line and the rows below the panel stay where they are.
/// Children are drawn at their own widths, one after another, each in the full height of its line. Children that are not
/// visible take no room and no spacing, as in a WrapPanel.
/// </summary>
public sealed class ReservedWrapPanel : Panel
{
    /// <summary>The width a child's line break counts for it; its own width when that is more.</summary>
    public static readonly AttachedProperty<double> ReservedWidthProperty =
        AvaloniaProperty.RegisterAttached<ReservedWrapPanel, Control, double>("ReservedWidth");
    public static readonly StyledProperty<double> ItemSpacingProperty = AvaloniaProperty.Register<ReservedWrapPanel, double>(nameof(ItemSpacing));
    public static readonly StyledProperty<double> LineSpacingProperty = AvaloniaProperty.Register<ReservedWrapPanel, double>(nameof(LineSpacing));

    static ReservedWrapPanel()
    {
        AffectsMeasure<ReservedWrapPanel>(ItemSpacingProperty, LineSpacingProperty);
        AffectsParentMeasure<ReservedWrapPanel>(ReservedWidthProperty);
    }

    public static double GetReservedWidth(Control control) => control.GetValue(ReservedWidthProperty);
    public static void SetReservedWidth(Control control, double value) => control.SetValue(ReservedWidthProperty, value);
    public double ItemSpacing { get => GetValue(ItemSpacingProperty); set => SetValue(ItemSpacingProperty, value); }
    public double LineSpacing { get => GetValue(LineSpacingProperty); set => SetValue(LineSpacingProperty, value); }

    /// <summary>The line of each child, by index (-1 when not shown), as the last measure or arrange broke them.</summary>
    internal IReadOnlyList<int> LineOfChild => _lineOf;
    private int[] _lineOf = [];

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children) child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        double width = 0, height = 0;
        var lines = Lines(availableSize.Width);
        foreach (var line in lines) { width = Math.Max(width, line.Reserved); height += line.Height; }
        if (lines.Count > 1) height += LineSpacing * (lines.Count - 1);
        return new Size(double.IsFinite(availableSize.Width) ? Math.Min(width, availableSize.Width) : width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double y = 0;
        foreach (var line in Lines(finalSize.Width))
        {
            double x = 0;
            for (int i = line.First; i <= line.Last; i++)
            {
                var child = Children[i];
                if (!child.IsVisible) continue;
                child.Arrange(new Rect(x, y, child.DesiredSize.Width, line.Height));
                x += child.DesiredSize.Width + ItemSpacing;
            }
            y += line.Height + LineSpacing;
        }
        return finalSize;
    }

    private readonly record struct Line(int First, int Last, double Reserved, double Height);

    /// <summary>The lines in <paramref name="width"/>: each child counts its reserved width, or its own when that is more.</summary>
    private List<Line> Lines(double width)
    {
        var lines = new List<Line>();
        if (_lineOf.Length != Children.Count) _lineOf = new int[Children.Count];
        int first = -1, last = -1;
        double used = 0, height = 0;
        for (int i = 0; i < Children.Count; i++)
        {
            var child = Children[i];
            _lineOf[i] = -1;
            if (!child.IsVisible) continue;
            double step = Math.Max(child.DesiredSize.Width, GetReservedWidth(child));
            if (first >= 0 && used + ItemSpacing + step > width)
            {
                lines.Add(new Line(first, last, used, height));
                first = -1; used = 0; height = 0;
            }
            if (first < 0) { first = i; used = step; }
            else used += ItemSpacing + step;
            last = i; height = Math.Max(height, child.DesiredSize.Height);
            _lineOf[i] = lines.Count;
        }
        if (first >= 0) lines.Add(new Line(first, last, used, height));
        return lines;
    }
}
