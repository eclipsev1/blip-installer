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
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
    readonly Canvas canvas;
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

    public void PlaceCoveringMonitor(IntPtr sourceHwnd)
    {
        var h = new WindowInteropHelper(this).Handle;
        if (h == IntPtr.Zero) return;
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(sourceHwnd, ref info))
        {
            var mon = MonitorFromWindow(sourceHwnd, 2);
            if (!GetMonitorInfo(mon, ref info)) return;
        }
        MonL = info.rcMonitor.Left; MonT = info.rcMonitor.Top;
        MonW = info.rcMonitor.Right - info.rcMonitor.Left; MonH = info.rcMonitor.Bottom - info.rcMonitor.Top;
        SetWindowPosOverlay(h, new IntPtr(-1), MonL, MonT, MonW, MonH, 0x0040 | 0x0020 | 0x0010); // topmost/noactivate/show
    }

    public void UpdatePatches(List<(int x, int y, int w, int h, BitmapSource img)> patches)
    {
        canvas.Children.Clear();
        if (MonW <= 0 || MonH <= 0) return;
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        double sx = 1.0 / Math.Max(0.1, dpi.DpiScaleX), sy = 1.0 / Math.Max(0.1, dpi.DpiScaleY);
        canvas.Width = MonW * sx; canvas.Height = MonH * sy;
        foreach (var p in patches)
        {
            if (p.img == null || p.w <= 0 || p.h <= 0) continue;
            var im = new Image { Source = p.img, Width = p.w * sx, Height = p.h * sy, Stretch = System.Windows.Media.Stretch.Fill, SnapsToDevicePixels = true };
            Canvas.SetLeft(im, (p.x - MonL) * sx);
            Canvas.SetTop(im, (p.y - MonT) * sy);
            canvas.Children.Add(im);
        }
    }
}
