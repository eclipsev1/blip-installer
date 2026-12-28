using System;

namespace BlipUI;

/// <summary>Pure coordinate helpers for the real-screen overlay (capture pixels -> screen pixels -> WPF DIPs).</summary>
static class OverlayMath
{
    /// <summary>
    /// Maps a rectangle in capture pixels to physical screen pixels. The left/top edge is floored
    /// and the right/bottom edge is ceiled so the overlay never leaves a sub-pixel uncovered strip
    /// at fractional scaling or window-capture size differences.
    /// </summary>
    public static (int x, int y, int w, int h) CaptureRectToScreen(
        int capL, int capT, int capW, int capH, int srcW, int srcH,
        int x, int y, int w, int h)
    {
        if (capW <= 0 || capH <= 0 || srcW <= 0 || srcH <= 0 || w <= 0 || h <= 0) return (0, 0, 0, 0);
        int x0 = capL + (int)Math.Floor((long)x * capW / (double)srcW);
        int y0 = capT + (int)Math.Floor((long)y * capH / (double)srcH);
        int x1 = capL + (int)Math.Ceiling((long)(x + w) * capW / (double)srcW);
        int y1 = capT + (int)Math.Ceiling((long)(y + h) * capH / (double)srcH);
        int minX = capL, minY = capT, maxX = capL + capW, maxY = capT + capH;
        x0 = Math.Clamp(x0, minX, maxX);
        y0 = Math.Clamp(y0, minY, maxY);
        x1 = Math.Clamp(x1, minX, maxX);
        y1 = Math.Clamp(y1, minY, maxY);
        return (x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
    }

    /// <summary>Converts a physical screen rectangle inside the covered monitor into WPF DIPs.</summary>
    public static (double left, double top, double width, double height) ScreenRectToDip(
        int screenX, int screenY, int screenW, int screenH, int monL, int monT, double dpiScaleX, double dpiScaleY)
    {
        double sx = 1.0 / Math.Max(0.1, dpiScaleX);
        double sy = 1.0 / Math.Max(0.1, dpiScaleY);
        return ((screenX - monL) * sx, (screenY - monT) * sy, Math.Max(0, screenW) * sx, Math.Max(0, screenH) * sy);
    }
}
