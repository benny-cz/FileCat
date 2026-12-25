using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FileCat.App.Controls;

namespace FileCat.Rendering.Tests;

// M-13: the summary line's panel breaks its lines by reserved widths and draws each child at its own width.
public sealed class ReservedWrapPanelTests
{
    private static Border Item(double width) => new() { Width = width, Height = 20 };

    // A panel outside a window has no layout manager to pass a child's change up to it, so each layout starts afresh.
    private static void Layout(ReservedWrapPanel panel, double width)
    {
        panel.InvalidateMeasure();
        panel.Measure(new Size(width, double.PositiveInfinity));
        panel.Arrange(new Rect(0, 0, width, panel.DesiredSize.Height));
    }

    [AvaloniaFact]
    public void Lines_break_by_reserved_widths_while_children_take_their_own()
    {
        var a = Item(100); var b = Item(50); var c = Item(80);
        var panel = new ReservedWrapPanel { ItemSpacing = 10, LineSpacing = 2, Children = { a, b, c } };

        // 100 + 10 + 50 + 10 + 80 = 250: one line in 260.
        Layout(panel, 260);
        Assert.Equal([0, 0, 0], panel.LineOfChild);
        Assert.Equal(new Rect(110, 0, 50, 20), b.Bounds); Assert.Equal(new Rect(170, 0, 80, 20), c.Bounds);
        Assert.Equal(new Size(250, 20), panel.DesiredSize);

        // b reserves 120: 100 + 10 + 120 + 10 + 80 = 320, so c starts the second line; b still takes 50.
        ReservedWrapPanel.SetReservedWidth(b, 120);
        Layout(panel, 260);
        Assert.Equal([0, 0, 1], panel.LineOfChild);
        Assert.Equal(new Rect(110, 0, 50, 20), b.Bounds); Assert.Equal(new Rect(0, 22, 80, 20), c.Bounds);
        Assert.Equal(new Size(230, 42), panel.DesiredSize);

        // b grows within its reservation: no child changes its line, and the panel keeps its height.
        b.Width = 115;
        Layout(panel, 260);
        Assert.Equal([0, 0, 1], panel.LineOfChild);
        Assert.Equal(new Rect(110, 0, 115, 20), b.Bounds); Assert.Equal(new Rect(0, 22, 80, 20), c.Bounds);
        Assert.Equal(42, panel.DesiredSize.Height);

        // Past its reservation its own width counts: 100 + 10 + 150 = 260 still fits the first line, c stays on the second.
        b.Width = 150;
        Layout(panel, 260);
        Assert.Equal([0, 0, 1], panel.LineOfChild);
        b.Width = 151;
        Layout(panel, 260);
        Assert.Equal([0, 1, 1], panel.LineOfChild);

        // A hidden child takes no room and no spacing: b (reserving 120) and c share one line.
        b.Width = 115; a.IsVisible = false;
        Layout(panel, 260);
        Assert.Equal([-1, 0, 0], panel.LineOfChild);
        Assert.Equal(new Rect(0, 0, 115, 20), b.Bounds); Assert.Equal(new Rect(125, 0, 80, 20), c.Bounds);

        // Without a width to keep within, nothing wraps.
        a.IsVisible = true;
        panel.InvalidateMeasure();
        panel.Measure(Size.Infinity);
        Assert.Equal(new Size(100 + 10 + 120 + 10 + 80, 20), panel.DesiredSize);
    }
}
