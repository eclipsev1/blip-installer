using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace BlipUI;
public partial class Main
{
    [StructLayout(LayoutKind.Sequential)] struct SrcRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", EntryPoint = "GetWindowRect")] static extern bool GetWindowRectCapture(IntPtr hwnd, out SrcRect rect);
    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")] static extern int DwmGetWindowRectCapture(IntPtr hwnd, int attr, out SrcRect rect, int size);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    MaskOverlayWindow overlayWindow;
    readonly object overlayGate = new();
    List<(int x, int y, int w, int h, BitmapSource img)> overlayPending;
    bool overlayQueued;
    bool captureIsDisplay, CaptureSourceIsDisplay;
    IntPtr CaptureSourceHandle;
    int captureMapL, captureMapT, captureMapW, captureMapH;

    void CaptureGeometry(bool display, IntPtr handle, int width, int height)
    {
        captureIsDisplay = display;
        if (display)
        {
            var info = GetMonitorInfoFor(handle);
            if (info.Right > info.Left && info.Bottom > info.Top)
            {
                captureMapL = info.Left; captureMapT = info.Top;
                captureMapW = info.Right - info.Left; captureMapH = info.Bottom - info.Top;
            }
            else { captureMapL = 0; captureMapT = 0; captureMapW = width; captureMapH = height; }
        }
        else
        {
            SrcRect r;
            if (DwmGetWindowRectCapture(handle, 9, out r, Marshal.SizeOf<SrcRect>()) != 0) GetWindowRectCapture(handle, out r);
            captureMapL = r.Left; captureMapT = r.Top;
            captureMapW = Math.Max(1, r.Right - r.Left); captureMapH = Math.Max(1, r.Bottom - r.Top);
        }
    }

    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO_EX info);
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO_EX { public int cbSize; public SrcRect rcMonitor, rcWork; public uint dwFlags; }
    static SrcRect GetMonitorInfoFor(IntPtr monitor)
    {
        var info = new MONITORINFO_EX { cbSize = Marshal.SizeOf<MONITORINFO_EX>() };
        return GetMonitorInfo(monitor, ref info) ? info.rcMonitor : default;
    }

    void StartScreenOverlay(bool display, IntPtr sourceHandle)
    {
        try
        {
            if (sourceHandle == IntPtr.Zero) return;
            overlayWindow ??= new MaskOverlayWindow();
            if (!overlayWindow.IsLoaded)
            {
                overlayWindow.Show();
            }
            overlayWindow.PlaceCoveringMonitor(display ? sourceHandle : MonitorFromWindow(sourceHandle, 2));
        }
        catch { }
    }

    void StopScreenOverlay()
    {
        try
        {
            lock (overlayGate) { overlayPending = null; overlayQueued = false; }
            if (overlayWindow != null)
            {
                overlayWindow.UpdatePatches(new List<(int, int, int, int, BitmapSource)>());
                overlayWindow.Hide();
                overlayWindow.Close();
                overlayWindow = null;
            }
        }
        catch { }
    }

    void UpdateOverlayMonitor(IntPtr monitor)
    {
        if (monitor == IntPtr.Zero) return;
        try
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (liveVisible && overlayWindow != null) overlayWindow.PlaceCoveringMonitor(monitor);
            }));
        }
        catch { }
    }

    void PushOverlayPatches(List<(int x, int y, int w, int h, BitmapSource img)> patches)
    {
        if (!liveVisible) return;
        lock (overlayGate)
        {
            overlayPending = patches;
            if (overlayQueued) return;
            overlayQueued = true;
        }
        try
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                List<(int x, int y, int w, int h, BitmapSource img)> p;
                lock (overlayGate) { overlayQueued = false; p = overlayPending; overlayPending = null; }
                if (liveVisible && overlayWindow != null && p != null) overlayWindow.UpdatePatches(p);
            }), DispatcherPriority.Render);
        }
        catch { }
    }
}
