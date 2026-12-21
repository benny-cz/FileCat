using FileCat.Core.State;

namespace FileCat.App.Services;

internal readonly record struct DisplayWorkArea(int X, int Y, int Width, int Height, double Scaling);

/// <summary>Restores a saved normal rectangle in physical screen coordinates and logical window dimensions.</summary>
internal static class WindowPlacementPolicy
{
    internal static bool HasRestorableSize(WindowPlacement placement) =>
        double.IsFinite(placement.Width) && double.IsFinite(placement.Height) && placement.Width >= 200 && placement.Height >= 150;

    /// <summary>
    /// Room the system's title bar and borders take beside a window's own size, in logical pixels: a window is sized by
    /// its content, and Windows 10 and 11 add a 31-pixel title bar and an 8-pixel border below it.
    /// </summary>
    internal const double FrameAllowanceWidth = 16, FrameAllowanceHeight = 40;

    /// <summary>
    /// A first start's default size where it does not fit the primary display's work area with its title bar and
    /// borders: the largest size up to the default that does, its frame centred there; null where the default fits (or
    /// no display is known). A 1366 x 768 laptop leaves 728 pixels above the taskbar, where the 800-pixel default had
    /// its title bar above the screen.
    /// </summary>
    public static WindowPlacement? FitDefault(double width, double height, IReadOnlyList<DisplayWorkArea> displays)
    {
        // Callers pass the primary display first.
        var usable = displays.Where(d => d.Width > 0 && d.Height > 0 && double.IsFinite(d.Scaling) && d.Scaling is >= 0.25 and <= 8).ToArray();
        if (usable.Length == 0) return null;
        var area = usable[0];
        double roomWidth = area.Width / area.Scaling - FrameAllowanceWidth, roomHeight = area.Height / area.Scaling - FrameAllowanceHeight;
        if (width <= roomWidth && height <= roomHeight) return null;
        double fittedWidth = Math.Max(1, Math.Min(width, roomWidth)), fittedHeight = Math.Max(1, Math.Min(height, roomHeight));
        int frameWidth = (int)Math.Round((fittedWidth + FrameAllowanceWidth) * area.Scaling);
        int frameHeight = (int)Math.Round((fittedHeight + FrameAllowanceHeight) * area.Scaling);
        return new WindowPlacement
        {
            X = area.X + Math.Max(0, (area.Width - frameWidth) / 2),
            Y = area.Y + Math.Max(0, (area.Height - frameHeight) / 2),
            Width = fittedWidth,
            Height = fittedHeight,
        };
    }

    public static WindowPlacement? Restore(WindowPlacement? saved, IReadOnlyList<DisplayWorkArea> displays)
    {
        if (saved is null || !HasRestorableSize(saved)) return null;
        var usable = displays.Where(d => d.Width > 0 && d.Height > 0 &&
            double.IsFinite(d.Scaling) && d.Scaling is >= 0.25 and <= 8).ToArray();
        if (usable.Length == 0) return null;

        bool validPosition = double.IsFinite(saved.X) && double.IsFinite(saved.Y) &&
            saved.X is >= int.MinValue and <= int.MaxValue && saved.Y is >= int.MinValue and <= int.MaxValue;
        double bestOverlap = 0;
        int best = 0;
        if (validPosition)
        {
            for (int i = 0; i < usable.Length; i++)
            {
                var d = usable[i];
                double right = saved.X + saved.Width * d.Scaling;
                double bottom = saved.Y + saved.Height * d.Scaling;
                double w = Math.Max(0, Math.Min(right, (double)d.X + d.Width) - Math.Max(saved.X, d.X));
                double h = Math.Max(0, Math.Min(bottom, (double)d.Y + d.Height) - Math.Max(saved.Y, d.Y));
                double overlap = w * h;
                if (overlap <= bestOverlap) continue;
                bestOverlap = overlap;
                best = i;
            }
        }
        var area = usable[best]; // callers pass the primary display first
        // The saved size is the window's own: its title bar and borders must fit beside it. Clamped to the whole work
        // area, a size saved at 100 % ran under the taskbar after a change to 150 % (GUI audit 2026-12-17).
        double roomWidth = Math.Max(1, area.Width / area.Scaling - FrameAllowanceWidth);
        double roomHeight = Math.Max(1, area.Height / area.Scaling - FrameAllowanceHeight);
        double width = Math.Min(Math.Max(640, saved.Width), roomWidth);
        double height = Math.Min(Math.Max(420, saved.Height), roomHeight);
        int physicalWidth = Math.Min(area.Width, (int)Math.Round((width + FrameAllowanceWidth) * area.Scaling));
        int physicalHeight = Math.Min(area.Height, (int)Math.Round((height + FrameAllowanceHeight) * area.Scaling));
        int x = bestOverlap > 0
            ? (int)Math.Clamp(Math.Round(saved.X), area.X, (double)area.X + area.Width - physicalWidth)
            : area.X + (area.Width - physicalWidth) / 2;
        int y = bestOverlap > 0
            ? (int)Math.Clamp(Math.Round(saved.Y), area.Y, (double)area.Y + area.Height - physicalHeight)
            : area.Y + (area.Height - physicalHeight) / 2;
        return new WindowPlacement { X = x, Y = y, Width = width, Height = height, Maximized = saved.Maximized };
    }
}
