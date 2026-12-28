using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Area = System.Drawing.Rectangle;

namespace BlipUI;

/// <summary>
/// Bounded-resolution bilinear downscale for live detection. Detection runs on a small
/// opaque BGRA copy while the overlay patch pixels come from the full-resolution frame.
/// Pure helpers so sizing, scaling and color handling can be checked without a capture device.
/// </summary>
sealed class ScalePlan
{
    public const int MaxW = 1280, MaxH = 720;
    public readonly int SW, SH, DW, DH;
    readonly int[] x0, x1, xw;

    public static (int w, int h) Target(int w, int h)
    {
        if (w <= 0 || h <= 0) return (0, 0);
        double scale = Math.Min(1.0, Math.Min((double)MaxW / w, (double)MaxH / h));
        int dw = Math.Max(1, Math.Min(MaxW, (int)Math.Round(w * scale)));
        int dh = Math.Max(1, Math.Min(MaxH, (int)Math.Round(h * scale)));
        return (dw, dh);
    }

    public ScalePlan(int sw, int sh, int dw, int dh)
    {
        if (sw <= 0 || sh <= 0 || dw <= 0 || dh <= 0) throw new ArgumentOutOfRangeException(nameof(dw));
        SW = sw; SH = sh; DW = dw; DH = dh;
        x0 = new int[dw]; x1 = new int[dw]; xw = new int[dw];
        for (int x = 0; x < dw; x++)
        {
            long fx = (((2L * x + 1) * sw << 15) / dw) - 32768;
            if (fx < 0) fx = 0;
            int ix = (int)(fx >> 16);
            int frac = (int)((fx >> 8) & 0xFF);
            if (ix >= sw - 1) { ix = sw - 1; frac = 0; }
            if (ix < 0) { ix = 0; frac = 0; }
            x0[x] = ix; x1[x] = Math.Min(sw - 1, ix + 1); xw[x] = frac;
        }
    }

    /// <summary>Writes opaque BGRA pixels to dst (length >= DW * DH * 4). Alpha is forced to 255.</summary>
    public void Downscale(byte[] src, byte[] dst)
    {
        if (src == null || dst == null) throw new ArgumentNullException();
        if (src.Length < SW * SH * 4 || dst.Length < DW * DH * 4) throw new ArgumentException("Buffer too small.");
        var s = MemoryMarshal.Cast<byte, uint>(src.AsSpan(0, SW * SH * 4));
        var d = MemoryMarshal.Cast<byte, uint>(dst.AsSpan(0, DW * DH * 4));
        for (int y = 0; y < DH; y++)
        {
            long fy = (((2L * y + 1) * SH << 15) / DH) - 32768;
            if (fy < 0) fy = 0;
            int iy = (int)(fy >> 16);
            int wy = (int)((fy >> 8) & 0xFF);
            if (iy >= SH - 1) { iy = SH - 1; wy = 0; }
            if (iy < 0) { iy = 0; wy = 0; }
            int y1 = Math.Min(SH - 1, iy + 1);
            int row0 = iy * SW, row1 = y1 * SW;
            int drow = y * DW;
            for (int x = 0; x < DW; x++)
            {
                uint p00 = s[row0 + x0[x]], p01 = s[row0 + x1[x]];
                uint p10 = s[row1 + x0[x]], p11 = s[row1 + x1[x]];
                uint top = Blend(p00, p01, xw[x]);
                uint bot = Blend(p10, p11, xw[x]);
                d[drow + x] = Blend(top, bot, wy);
            }
        }
    }

    static uint Blend(uint a, uint b, int w)
    {
        uint ia = (uint)(256 - w), iw = (uint)w;
        uint rb = (((a & 0x00FF00FFu) * ia) + ((b & 0x00FF00FFu) * iw)) >> 8;
        uint g = (((a & 0x0000FF00u) * ia) + ((b & 0x0000FF00u) * iw)) >> 8;
        return 0xFF000000u | (rb & 0x00FF00FFu) | (g & 0x0000FF00u);
    }

    /// <summary>Maps a rectangle in detection pixels to full-resolution capture pixels (floor/ceil, clamped).</summary>
    public static Area ToSource(Area r, int dw, int dh, int sw, int sh)
    {
        if (dw <= 0 || dh <= 0 || sw <= 0 || sh <= 0 || r.Width <= 0 || r.Height <= 0) return Area.Empty;
        int l = (int)Math.Floor((long)r.Left * sw / (double)dw);
        int t = (int)Math.Floor((long)r.Top * sh / (double)dh);
        int ri = (int)Math.Ceiling((long)r.Right * sw / (double)dw);
        int b = (int)Math.Ceiling((long)r.Bottom * sh / (double)dh);
        l = Math.Clamp(l, 0, sw); t = Math.Clamp(t, 0, sh);
        ri = Math.Clamp(ri, 0, sw); b = Math.Clamp(b, 0, sh);
        return Area.FromLTRB(l, t, Math.Max(l, ri), Math.Max(t, b));
    }
}

sealed class LivePatch
{
    public Area Rect;
    public int Cat;
    public byte[] Ring = Array.Empty<byte>();
    public byte[] RingValid = Array.Empty<byte>();
    public long LastSeenMs;
    public object Image;
    public Area ImageRect;
    public ulong ImageHash;
    public long NextRefreshMs;
}

/// <summary>
/// Keeps overlay patches stable while the content around them stays put. A display capture
/// contains the overlay itself, so a latched patch hides its own text and is only released
/// when pixels outside every patch change. A window capture does not contain the overlay,
/// so detections stay authoritative there and a short hold bridges single-frame misses.
/// Pure state machine over BGRA frames so it can be checked offscreen.
/// </summary>
sealed class LiveMaskTracker
{
    public readonly bool Display;
    public readonly long HoldMs;
    readonly List<LivePatch> patches = new();
    public IReadOnlyList<LivePatch> Patches => patches;

    public LiveMaskTracker(bool display, long holdMs = 240)
    {
        Display = display;
        HoldMs = holdMs;
    }

    public void Reset() => patches.Clear();

    public bool Update(byte[] pixels, int w, int h, IReadOnlyList<(Area rect, int cat)> detections, long nowMs)
    {
        bool changed = false;
        var cover = new List<Area>(patches.Count + (detections?.Count ?? 0));
        for (int i = 0; i < patches.Count; i++) cover.Add(patches[i].Rect);
        for (int i = patches.Count - 1; i >= 0; i--)
        {
            var p = patches[i];
            bool remove = false;
            if (!Display && nowMs - p.LastSeenMs > HoldMs) remove = true;
            if (!remove)
            {
                var ring = OverlayLatch.SampleRing(pixels, w, h, p.Rect, cover, out var valid);
                if (OverlayLatch.Difference(p.Ring, p.RingValid, ring, valid) >= OverlayLatch.ChangeThreshold) remove = true;
            }
            if (remove) { patches.RemoveAt(i); changed = true; }
        }
        cover.Clear();
        for (int i = 0; i < patches.Count; i++) cover.Add(patches[i].Rect);
        var fresh = new List<LivePatch>();
        if (detections != null)
        {
            foreach (var (rect, cat) in detections)
            {
                if (rect.Width <= 0 || rect.Height <= 0) continue;
                bool found = false;
                for (int i = 0; i < patches.Count; i++)
                {
                    if (!patches[i].Rect.IntersectsWith(rect)) continue;
                    patches[i].LastSeenMs = nowMs;
                    found = true;
                    break;
                }
                if (!found)
                    for (int i = 0; i < fresh.Count; i++)
                        if (fresh[i].Rect.IntersectsWith(rect)) { found = true; break; }
                if (found) continue;
                fresh.Add(new LivePatch { Rect = rect, Cat = cat, LastSeenMs = nowMs });
                changed = true;
            }
        }
        if (fresh.Count > 0)
        {
            for (int i = 0; i < fresh.Count; i++) cover.Add(fresh[i].Rect);
            foreach (var p in fresh)
            {
                p.Ring = OverlayLatch.SampleRing(pixels, w, h, p.Rect, cover, out p.RingValid);
                patches.Add(p);
            }
        }
        return changed;
    }
}

static class LivePixels
{
    /// <summary>FNV-1a over a capture-pixel rectangle (BGRA), used to refresh window-capture patch images.</summary>
    public static ulong HashRect(byte[] pixels, int width, int height, Area r)
    {
        if (pixels == null || width <= 0 || height <= 0 || r.Width <= 0 || r.Height <= 0) return 0;
        int l = Math.Clamp(r.Left, 0, width), t = Math.Clamp(r.Top, 0, height);
        int ri = Math.Clamp(r.Right, l, width), b = Math.Clamp(r.Bottom, t, height);
        var data = MemoryMarshal.Cast<byte, uint>(pixels);
        ulong hash = 14695981039346656037UL;
        for (int y = t; y < b; y++)
        {
            int row = y * width;
            for (int x = l; x < ri; x++)
            {
                hash ^= data[row + x];
                hash *= 1099511628211UL;
            }
        }
        return hash;
    }
}
