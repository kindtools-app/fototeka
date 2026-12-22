namespace Fototeka;

/// <summary>A rectangle in screen pixels.</summary>
public readonly record struct ScreenRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

/// <summary>Keeps the window on the screen: a TV with a large Windows scale has less room than the window's normal size.</summary>
public static class WindowFit
{
    /// <summary>
    /// Where the window has to go, or null when it can stay. A window that is not larger than the work area stays where
    /// the user put it (also partly outside the screen); a larger one is cut to the work area and moved inside, and one
    /// left completely outside (its screen was unplugged) comes back.
    /// </summary>
    public static ScreenRect? Fit(ScreenRect window, ScreenRect work)
    {
        if (work.Width <= 0 || work.Height <= 0) return null;
        bool tooBig = window.Width > work.Width || window.Height > work.Height;
        bool outside = window.Right <= work.Left || window.Left >= work.Right || window.Bottom <= work.Top || window.Top >= work.Bottom;
        if (!tooBig && !outside) return null;
        int w = Math.Min(window.Width, work.Width), h = Math.Min(window.Height, work.Height);
        int x = Math.Clamp(window.Left, work.Left, work.Right - w), y = Math.Clamp(window.Top, work.Top, work.Bottom - h);
        return new ScreenRect(x, y, x + w, y + h);
    }

    /// <summary>
    /// The place kept from the last start, wholly inside the work area of today's screen: the resolution, the Windows
    /// scale or the screen itself may have changed since. Not smaller than the smallest allowed size (in units), or
    /// Windows would enlarge the window later, past the edge.
    /// </summary>
    public static ScreenRect Inside(WindowPlace saved, ScreenRect work, double scale, double minWidth, double minHeight)
    {
        var window = saved.Rect;
        if (work.Width <= 0 || work.Height <= 0) return window;
        int w = (int)Math.Round(Math.Min(Math.Max(window.Width * scale / saved.Scale, minWidth * scale), work.Width));
        int h = (int)Math.Round(Math.Min(Math.Max(window.Height * scale / saved.Scale, minHeight * scale), work.Height));
        int x = Math.Clamp(window.Left, work.Left, work.Right - w), y = Math.Clamp(window.Top, work.Top, work.Bottom - h);
        return new ScreenRect(x, y, x + w, y + h);
    }
}
