using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace BlipUI;

/// <summary>Click-through transparent window drawing masked patches over the real display so any screen capture sees the covers.</summary>
sealed class MaskOverlayWindow : Window
{
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr h, int index, IntPtr value);
    [DllImport("user32.dll", EntryPoint = "SetWindowPos")] static extern bool SetWindowPosOverlay(IntPtr h, IntPtr after, int x, int y, int w, int ht, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
    readonly Canvas canvas;
    readonly List<Image> pool = new();
    IntPtr monitorHandle;
    public int MonL, MonT, MonW, MonH;
    double lastCanvasW = -1, lastCanvasH = -1;

    public MaskOverlayWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        ResizeMode = ResizeMode.NoResize;
        Width = 1; Height = 1;
        canvas = new Canvas { IsHitTestVisible = false, Background = System.Windows.Media.Brushes.Transparent };
        Content = canvas;
        Closed += (_, _) => { pool.Clear(); canvas.Children.Clear(); };
        // A per-monitor DPI change can make WPF resize the window from its 1x1 DIP defaults;
        // re-apply the full physical monitor rectangle after the DPI change settles.
        DpiChanged += (_, _) =>
        {
            var mon = monitorHandle;
            if (mon != IntPtr.Zero) Dispatcher.BeginInvoke(new Action(() => PlaceCoveringMonitor(mon)));
        };
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            if (h == IntPtr.Zero) return;
            long ex = GetWindowLongPtr(h, -20).ToInt64();
            ex |= 0x00000020L | 0x00080000L | 0x08000000L | 0x00000080L; // transparent | layered | noactivate | toolwindow
            SetWindowLongPtr(h, -20, new IntPtr(ex));
            var src = HwndSource.FromHwnd(h);
            src?.AddHook((IntPtr hw, int msg, IntPtr wp, IntPtr lp, ref bool handled) =>
            {
                if (msg == 0x0084) { handled = true; return new IntPtr(-1); } // WM_NCHITTEST -> HTTRANSPARENT
                return IntPtr.Zero;
            });
        };
    }

    public void PlaceCoveringMonitor(IntPtr monitor)
    {
        var h = new WindowInteropHelper(this).Handle;
        if (h == IntPtr.Zero || monitor == IntPtr.Zero) return;
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref info)) return;
        monitorHandle = monitor;
        MonL = info.rcMonitor.Left; MonT = info.rcMonitor.Top;
        MonW = info.rcMonitor.Right - info.rcMonitor.Left; MonH = info.rcMonitor.Bottom - info.rcMonitor.Top;
        SetWindowPosOverlay(h, new IntPtr(-1), MonL, MonT, MonW, MonH, 0x0040 | 0x0020 | 0x0010); // topmost/noactivate/show
        lastCanvasW = lastCanvasH = -1;
    }

    (double sx, double sy) CurrentDpiScale(IntPtr h)
    {
        uint dpi = h != IntPtr.Zero ? GetDpiForWindow(h) : 0;
        if (dpi >= 48) return (dpi / 96.0, dpi / 96.0);
        var d = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        return (Math.Max(0.1, d.DpiScaleX), Math.Max(0.1, d.DpiScaleY));
    }

    /// <summary>
    /// Retained patch drawing: Image children are reused and only changed patches are touched.
    /// The old implementation cleared and rebuilt the Canvas on every captured frame.
    /// </summary>
    public void UpdatePatches(IReadOnlyList<(int x, int y, int w, int h, BitmapSource img)> patches)
    {
        var h = new WindowInteropHelper(this).Handle;
        var (scaleX, scaleY) = CurrentDpiScale(h);
        if (MonW > 0 && MonH > 0)
        {
            double cw = MonW / Math.Max(0.1, scaleX), ch = MonH / Math.Max(0.1, scaleY);
            if (cw != lastCanvasW) { canvas.Width = cw; lastCanvasW = cw; }
            if (ch != lastCanvasH) { canvas.Height = ch; lastCanvasH = ch; }
        }
        int count = patches?.Count ?? 0;
        int need = Math.Min(count, 512);
        while (pool.Count < need)
        {
            var added = new Image { Stretch = System.Windows.Media.Stretch.Fill, SnapsToDevicePixels = true, IsHitTestVisible = false };
            pool.Add(added);
            canvas.Children.Add(added);
        }
        for (int i = 0; i < pool.Count; i++)
        {
            var im = pool[i];
            if (patches == null || i >= need || patches[i].img == null || patches[i].w <= 0 || patches[i].h <= 0)
            {
                if (im.Visibility != Visibility.Collapsed) im.Visibility = Visibility.Collapsed;
                continue;
            }
            var p = patches[i];
            var (left, top, width, height) = OverlayMath.ScreenRectToDip(p.x, p.y, p.w, p.h, MonL, MonT, scaleX, scaleY);
            if (!ReferenceEquals(im.Source, p.img)) im.Source = p.img;
            if (im.Width != width) im.Width = width;
            if (im.Height != height) im.Height = height;
            if (Canvas.GetLeft(im) != left) Canvas.SetLeft(im, left);
            if (Canvas.GetTop(im) != top) Canvas.SetTop(im, top);
            if (im.Visibility != Visibility.Visible) im.Visibility = Visibility.Visible;
        }
    }
}
