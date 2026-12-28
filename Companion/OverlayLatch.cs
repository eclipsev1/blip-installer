using System;
using System.Collections.Generic;
using Area = System.Drawing.Rectangle;

namespace BlipUI;

sealed class MaskLatch
{
    public Area Rect;
    public int Cat;
    public byte[] Ring;
    public byte[] RingValid;
}

/// <summary>
/// The mask overlay is drawn on the real display and is therefore part of the display capture.
/// Once a patch covers text, the next frame no longer contains the text, so a patch is latched
/// until the pixels just outside it change (scroll, app switch, resize). Pixels covered by any
/// other mask patch are excluded so neighbouring patches do not invalidate each other. Pure
/// helpers so the sampling and change threshold can be checked without a screen capture.
/// </summary>
static class OverlayLatch
{
    const int Pad = 28;
    const int PixelDelta = 24;
    const int TargetSamples = 3000;
    public const double ChangeThreshold = 0.18;

    public static byte[] SampleRing(byte[] pixels, int w, int h, Area rect, IReadOnlyList<Area> cover, out byte[] valid)
    {
        valid = Array.Empty<byte>();
        if (pixels == null || w <= 0 || h <= 0 || pixels.Length < w * h * 4) return Array.Empty<byte>();
        if (rect.Width <= 0 || rect.Height <= 0) return Array.Empty<byte>();
        int x0 = Math.Max(0, rect.Left - Pad), y0 = Math.Max(0, rect.Top - Pad);
        int x1 = Math.Min(w, rect.Right + Pad), y1 = Math.Min(h, rect.Bottom + Pad);
        if (x1 <= x0 || y1 <= y0) return Array.Empty<byte>();
        long ringPixels = (long)(x1 - x0) * (y1 - y0) - (long)Math.Max(0, Math.Min(x1, rect.Right) - Math.Max(x0, rect.Left)) * Math.Max(0, Math.Min(y1, rect.Bottom) - Math.Max(y0, rect.Top));
        int step = Math.Max(2, (int)Math.Ceiling(Math.Sqrt(Math.Max(1, ringPixels) / (double)TargetSamples)));
        int count = 0;
        for (int y = y0; y < y1; y += step)
            for (int x = x0; x < x1; x += step)
                if (x < rect.Left || x >= rect.Right || y < rect.Top || y >= rect.Bottom) count++;
        var ring = new byte[count * 3];
        valid = new byte[count];
        int k = 0;
        for (int y = y0; y < y1; y += step)
        {
            for (int x = x0; x < x1; x += step)
            {
                if (x >= rect.Left && x < rect.Right && y >= rect.Top && y < rect.Bottom) continue;
                bool covered = false;
                if (cover != null)
                    for (int c = 0; c < cover.Count; c++)
                        if (cover[c].Contains(x, y)) { covered = true; break; }
                if (!covered)
                {
                    int i = (y * w + x) * 4;
                    ring[k * 3] = pixels[i]; ring[k * 3 + 1] = pixels[i + 1]; ring[k * 3 + 2] = pixels[i + 2];
                    valid[k] = 1;
                }
                k++;
            }
        }
        return ring;
    }

    public static double Difference(byte[] a, byte[] validA, byte[] b, byte[] validB)
    {
        if (a == null || b == null || a.Length != b.Length || validA == null || validB == null || validA.Length != validB.Length) return 1.0;
        if (a.Length == 0) return 0.0;
        int samples = a.Length / 3, compared = 0, changed = 0;
        for (int k = 0; k < samples; k++)
        {
            if (validA[k] == 0 || validB[k] == 0) continue;
            compared++;
            int i = k * 3;
            if (Math.Abs(a[i] - b[i]) > PixelDelta || Math.Abs(a[i + 1] - b[i + 1]) > PixelDelta || Math.Abs(a[i + 2] - b[i + 2]) > PixelDelta) changed++;
        }
        if (compared == 0) return 0.0;
        return (double)changed / compared;
    }
}
