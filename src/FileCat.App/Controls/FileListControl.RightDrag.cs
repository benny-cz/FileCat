using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using FileCat.Core.Listing;

namespace FileCat.App.Controls;

public sealed partial class FileListControl
{
    private sealed record RightPress(IPointer Pointer, Point Start, Point ContentStart, int Row, bool Extended, bool Mark)
    {
        public Point Position { get; set; } = Start;
        public Point LastContentPoint { get; set; } = ContentStart;
        public bool Dragging { get; set; }
    }

    private RightPress? _rightPress;
    private DispatcherTimer? _rightDragScrollTimer;

    private double ListBodyTop => PictureMode ? 0 : _headerHeight;
    private double ListBodyBottom => Bounds.Height - (!PictureMode && _hbar.IsVisible ? HorizontalBarHeight : 0);
    private int DragColumns => PictureMode ? _pictureColumns : 1;
    private double DragRowHeight => PictureMode ? PictureTileHeight : _rowHeight;
    private double DragScrollOffset => _topRow / DragColumns * DragRowHeight;

    private bool IsInListBody(Point point) =>
        point.X >= 0 && point.X < _horizontalViewport && point.Y >= ListBodyTop && point.Y < ListBodyBottom;

    private static bool PassedDragThreshold(Point start, Point position) =>
        Math.Abs(position.X - start.X) > 6 || Math.Abs(position.Y - start.Y) > 6;

    private Point DragContentPoint(Point point) =>
        new(Math.Clamp(point.X, 0, _horizontalViewport),
            DragScrollOffset + Math.Clamp(point.Y - ListBodyTop, 0, Math.Max(0, ListBodyBottom - ListBodyTop - 0.001)));

    private int DragRowAt(double y) => (int)(y / DragRowHeight);
    private int DragColumnAt(double x) => PictureMode ? Math.Min(_pictureColumns - 1, (int)(x / PictureTileWidth)) : 0;

    private void BeginRightPress(PointerPressedEventArgs e, Point position, int row)
    {
        bool extended = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        bool mark = row >= 0 && !_listing!.IsVisibleMarked(row);
        _rightPress = new RightPress(e.Pointer, position, DragContentPoint(position), row, extended, mark);
        e.Pointer.Capture(this);
        WithdrawTip();
    }

    private void MoveRightPress(RightPress press, Point position)
    {
        if (_listing is not { IsDisposed: false } listing || !press.Dragging && !PassedDragThreshold(press.Start, position))
            return;

        Point contentPoint = DragContentPoint(position);
        bool starting = !press.Dragging;
        press.Dragging = true;
        press.Position = position;
        if (press.Row >= 0)
        {
            if (starting || press.LastContentPoint != contentPoint)
                SweepMarks(listing, press.LastContentPoint, contentPoint, press.Mark);
            if (starting)
            {
                listing.SetFocus(press.Row);
                SetRangeAnchor(press.Row);
                Tab?.OnUserMovedFocus();
            }
        }
        else
        {
            if (starting) listing.UnmarkEverything();
            var previous = SelectionBoxCells(press.ContentStart, press.LastContentPoint);
            var current = SelectionBoxCells(press.ContentStart, contentPoint);
            if (current != previous)
            {
                var shared = previous.Intersect(current);
                SetBoxDifference(listing, previous, shared, false);
                SetBoxDifference(listing, current, shared, true);
            }
            InvalidateVisual();
        }
        press.LastContentPoint = contentPoint;

        if (ReferenceEquals(_rightPress, press) && RightDragScrollDirection(position) != 0)
        {
            _rightDragScrollTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(85), DispatcherPriority.Input, OnRightDragScroll);
            _rightDragScrollTimer.Start();
        }
        else _rightDragScrollTimer?.Stop();
    }

    private void ReleaseRightPress(RightPress press, Point position)
    {
        MoveRightPress(press, position);
        if (!ReferenceEquals(_rightPress, press)) return;
        EndRightPress();
        if (press.Dragging || !IsInListBody(position) || _listing is not { IsDisposed: false } listing) return;

        ContextWithShift = press.Extended;
        if (press.Row < 0)
        {
            BackgroundContextRequested?.Invoke(this, position);
            return;
        }
        if (!listing.IsVisibleMarked(press.Row))
        {
            listing.UnmarkEverything();
            listing.SetFocus(press.Row);
        }
        ContextMenuRequested?.Invoke(this, (position, listing.GetStoreIndex(press.Row)));
    }

    private void EndRightPress()
    {
        if (_rightPress is not { } press) return;
        _rightPress = null;
        _rightDragScrollTimer?.Stop();
        if (press.Pointer.Captured == this) press.Pointer.Capture(null);
        if (press.Dragging && press.Row < 0) InvalidateVisual();
    }

    private int RightDragScrollDirection(Point position) =>
        position.Y < ListBodyTop && _topRow > 0 ? -1 :
        position.Y >= ListBodyBottom && _topRow < MaximumTopRow ? 1 : 0;

    private void OnRightDragScroll(object? sender, EventArgs e)
    {
        if (_rightPress is not { Dragging: true } press) return;
        int direction = RightDragScrollDirection(press.Position);
        if (direction == 0)
        {
            _rightDragScrollTimer?.Stop();
            return;
        }
        ScrollToTopRow(_topRow + direction * VerticalScrollStep);
        MoveRightPress(press, press.Position);
    }

    private void SweepMarks(ListingModel listing, Point from, Point to, bool mark)
    {
        if (from.Y > to.Y) (from, to) = (to, from);
        int first = DragRowAt(from.Y), last = DragRowAt(to.Y);
        if (!PictureMode)
        {
            SetDragCells(listing, first, last + 1, 0, 1, mark);
            return;
        }

        // Intersect the pointer's path with each tile row. A fast vertical move stays in its own column.
        double dy = to.Y - from.Y;
        double dx = to.X - from.X;
        for (int row = first; row <= last; row++)
        {
            double top = dy == 0 ? from.X : from.X + dx * Math.Clamp((row * DragRowHeight - from.Y) / dy, 0, 1);
            double bottom = dy == 0 ? to.X : from.X + dx * Math.Clamp(((row + 1) * DragRowHeight - from.Y) / dy, 0, 1);
            SetDragCells(listing, row, row + 1, DragColumnAt(Math.Min(top, bottom)), DragColumnAt(Math.Max(top, bottom)) + 1, mark);
        }
    }

    private PixelRect SelectionBoxCells(Point from, Point to)
    {
        int left = DragColumnAt(Math.Min(from.X, to.X)), right = DragColumnAt(Math.Max(from.X, to.X));
        int top = DragRowAt(Math.Min(from.Y, to.Y)), bottom = DragRowAt(Math.Max(from.Y, to.Y));
        return new PixelRect(left, top, right - left + 1, bottom - top + 1);
    }

    private void SetBoxDifference(ListingModel listing, PixelRect box, PixelRect shared, bool mark)
    {
        // Update just the strips that entered or left the box. Both boxes contain the press point.
        SetDragCells(listing, box.Y, shared.Y, box.X, box.Right, mark);
        SetDragCells(listing, shared.Bottom, box.Bottom, box.X, box.Right, mark);
        SetDragCells(listing, shared.Y, shared.Bottom, box.X, shared.X, mark);
        SetDragCells(listing, shared.Y, shared.Bottom, shared.Right, box.Right, mark);
    }

    private void SetDragCells(ListingModel listing, int top, int bottom, int left, int right, bool mark)
    {
        if (top >= bottom || left >= right) return;
        int columns = DragColumns;
        if (left == 0 && right == columns)
        {
            int first = top * columns;
            if (first < listing.VisibleCount)
                listing.SetMarkRange(first, bottom * columns - 1, mark);
            return;
        }
        for (int row = top; row < bottom; row++)
        {
            int first = row * columns + left;
            if (first >= listing.VisibleCount) break;
            listing.SetMarkRange(first, row * columns + right - 1, mark);
        }
    }

    private void RenderSelectionBox(DrawingContext dc)
    {
        if (_rightPress is not { Dragging: true, Row: < 0 } press) return;
        var viewportOffset = new Vector(0, ListBodyTop - DragScrollOffset);
        var box = new Rect(press.ContentStart + viewportOffset, press.LastContentPoint + viewportOffset).Normalize();
        using var clip = dc.PushClip(new Rect(0, ListBodyTop, _horizontalViewport, Math.Max(0, ListBodyBottom - ListBodyTop)));
        dc.DrawRectangle(null, new Pen(_focusBorder, 1, DashStyle.Dash),
            new Rect(box.Position, new Size(Math.Max(1, box.Width), Math.Max(1, box.Height))));
    }
}
