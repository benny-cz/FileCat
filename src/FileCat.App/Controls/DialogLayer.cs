using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace FileCat.App.Controls;

/// <summary>
/// A modal's backdrop. It centers a centered dialog when the dialog opens and when the window's size changes, and
/// otherwise keeps the dialog's top edge in place: a dialog whose content grows or shrinks (a validation message, a
/// wrapped path, a destination choice) no longer re-centers and moves its controls away from the pointer. A dialog
/// that has grown past the bottom moves up only as far as it must, and stays there when it shrinks again.
/// </summary>
internal sealed class DialogLayer : Border
{
    protected override Type StyleKeyOverride => typeof(Border);

    private double? _top;
    private Size _sizeAtAnchor;

    /// <summary>The dialog's top offset inside the layer while it is anchored; null before the first arrangement.</summary>
    internal double? AnchoredTop => _top;

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Child is not { } child || child.VerticalAlignment != VerticalAlignment.Center)
        {
            _top = null;
            return base.ArrangeOverride(finalSize);
        }
        var inner = new Rect(finalSize).Deflate(Padding + BorderThickness);
        double height = Math.Min(child.DesiredSize.Height, inner.Height);
        if (_top is null || _sizeAtAnchor != finalSize)
        {
            _top = Math.Max(0, (inner.Height - height) / 2);
            _sizeAtAnchor = finalSize;
        }
        double top = Math.Clamp(_top.Value, 0, Math.Max(0, inner.Height - height));
        // A dialog that had to move up stays there when its content shrinks again: going back down moved the field
        // under the caret while the user typed (RC test, 18 December 2026: a review of a long destination, at
        // 1024 × 768, moved 30 px down when a typed path was refused and its mapping lines went away).
        _top = top;
        child.Arrange(new Rect(inner.X, inner.Y + top, inner.Width, height));
        return finalSize;
    }
}
