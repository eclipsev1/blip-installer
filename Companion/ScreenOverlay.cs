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
    IntPtr monitorHandle;
    public int MonL, MonT, MonW, MonH;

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
    }

    (double sx, double sy) CurrentDpiScale(IntPtr h)
    {
        uint dpi = h != IntPtr.Zero ? GetDpiForWindow(h) : 0;
        if (dpi >= 48) return (dpi / 96.0, dpi / 96.0);
        var d = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        return (Math.Max(0.1, d.DpiScaleX), Math.Max(0.1, d.DpiScaleY));
    }

    public void UpdatePatches(List<(int x, int y, int w, int h, BitmapSource img)> patches)
    {
        canvas.Children.Clear();
        if (MonW <= 0 || MonH <= 0) return;
        var h = new WindowInteropHelper(this).Handle;
        var (scaleX, scaleY) = CurrentDpiScale(h);
        double sx = 1.0 / scaleX, sy = 1.0 / scaleY;
        canvas.Width = MonW * sx; canvas.Height = MonH * sy;
        foreach (var p in patches)
        {
            if (p.img == null || p.w <= 0 || p.h <= 0) continue;
            var (left, top, width, height) = OverlayMath.ScreenRectToDip(p.x, p.y, p.w, p.h, MonL, MonT, scaleX, scaleY);
            var im = new Image { Source = p.img, Width = width, Height = height, Stretch = System.Windows.Media.Stretch.Fill, SnapsToDevicePixels = true };
            Canvas.SetLeft(im, left);
            Canvas.SetTop(im, top);
            canvas.Children.Add(im);
        }
    }
}
