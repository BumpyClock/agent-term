namespace AgentTerm_App;

/// <summary>A rectangle in physical screen pixels.</summary>
internal readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;

    /// <summary>The shared area. Width or height is zero or less when the rectangles do not meet.</summary>
    public PixelRect Intersect(PixelRect other)
    {
        var x = Math.Max(X, other.X);
        var y = Math.Max(Y, other.Y);
        return new(x, y, Math.Min(Right, other.Right) - x, Math.Min(Bottom, other.Bottom) - y);
    }
}

/// <param name="WorkArea">The screen without the taskbar.</param>
/// <param name="Scale">Physical pixels per DIP.</param>
internal readonly record struct Display(PixelRect WorkArea, double Scale);

/// <summary>
/// Decides where a saved window opens on the screens that exist now. It keeps its saved bounds while it can be dragged from
/// there. A window that has to move ends up wholly inside one work area.
/// </summary>
internal static class WindowPlacementPolicy
{
    private const int DefaultWidth = 1040;
    private const int DefaultHeight = 760;
    private const int CascadeStep = 30;
    // The title bar holds tabs and buttons. Only the gap between them drags, and TabDragRegion keeps it at least this wide.
    private const int DragWidth = 48;
    private const int DragHeight = 32;
    // Settings, GitHub, minimize, maximize and close, to the right of the gap.
    private const int ButtonsWidth = 220;

    /// <summary>The default size in DIPs, moved and shrunk only as far as the screen needs.</summary>
    public static PixelRect Default(int x, int y, Display display) =>
        FitInside(new(x, y, (int)Math.Round(DefaultWidth * display.Scale), (int)Math.Round(DefaultHeight * display.Scale)), display.WorkArea);

    /// <param name="displays">Every connected screen. Must not be empty.</param>
    /// <param name="occupied">Bounds of other AgentTerm windows, which the result avoids covering exactly.</param>
    public static PixelRect Resolve(SavedWindow saved, IReadOnlyList<Display> displays, IReadOnlyList<PixelRect> occupied)
    {
        var display = FindDisplay(ToPixels(saved, saved.Scale), displays);
        var bounds = ToPixels(saved, display.Scale);
        if (!CanDrag(bounds, display.Scale, displays)) bounds = FitInside(bounds, display.WorkArea);
        return Cascade(bounds, display, occupied);
    }

    private static PixelRect ToPixels(SavedWindow saved, double scale) =>
        new(saved.X, saved.Y, (int)Math.Round(saved.Width * scale), (int)Math.Round(saved.Height * scale));

    /// <summary>The screen showing most of the window or, when none shows any, the closest one.</summary>
    private static Display FindDisplay(PixelRect bounds, IReadOnlyList<Display> displays)
    {
        return displays.MaxBy(display =>
        {
            var shared = bounds.Intersect(display.WorkArea);
            if (shared is { Width: > 0, Height: > 0 }) return (double)shared.Width * shared.Height;
            // A negative extent is the gap between the rectangles on that axis.
            return -double.Hypot(Math.Min(shared.Width, 0), Math.Min(shared.Height, 0));
        });
    }

    /// <summary>
    /// Whether at least half of the draggable gap, each way, is on one screen. A window too narrow to hold the gap never passes.
    /// </summary>
    private static bool CanDrag(PixelRect bounds, double scale, IReadOnlyList<Display> displays)
    {
        var gap = new PixelRect(bounds.Right - (int)((ButtonsWidth + DragWidth) * scale), bounds.Y,
            (int)(DragWidth * scale), (int)(DragHeight * scale));
        return gap.X >= bounds.X && displays.Any(display =>
        {
            var visible = gap.Intersect(display.WorkArea);
            return visible.Width >= gap.Width / 2 && visible.Height >= gap.Height / 2;
        });
    }

    private static PixelRect FitInside(PixelRect bounds, PixelRect area)
    {
        var width = Math.Min(bounds.Width, area.Width);
        var height = Math.Min(bounds.Height, area.Height);
        return new(Math.Clamp(bounds.X, area.X, area.Right - width), Math.Clamp(bounds.Y, area.Y, area.Bottom - height), width, height);
    }

    private static PixelRect Cascade(PixelRect bounds, Display display, IReadOnlyList<PixelRect> occupied)
    {
        var area = display.WorkArea;
        var step = (int)Math.Round(CascadeStep * display.Scale);
        // One try per window. A window with little or no room to move can still end on a taken spot, and it opens there.
        for (var i = 0; i < occupied.Count && occupied.Any(other => other.X == bounds.X && other.Y == bounds.Y); i++)
        {
            var next = bounds with { X = bounds.X + step, Y = bounds.Y + step };
            var inside = FitInside(next, area);
            // Past the right or bottom edge, start over from the opposite one.
            bounds = inside with { X = next.X > inside.X ? area.X : inside.X, Y = next.Y > inside.Y ? area.Y : inside.Y };
        }
        return bounds;
    }
}
