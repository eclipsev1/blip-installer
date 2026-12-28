using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Windows.Graphics.Capture;

namespace BlipUI;
public partial class Main
{
    // Neither handles nor executable paths go to the WebView. Tokens expire on refresh.
    sealed record Source(IntPtr Handle, uint ProcessId, string Name, string Subtitle,
                         string Icon = null, string Device = null, int Width = 0, int Height = 0, bool Primary = false)
    {
        public string Key { get; } = Guid.NewGuid().ToString("N");
    }
    List<Source> choices = new();
    int generation;

    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MonitorInfo
    {
        public int Size;
        public Rect Area, Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }
    delegate bool WindowCallback(IntPtr w, IntPtr data);
    delegate bool MonitorCallback(IntPtr monitor, IntPtr dc, IntPtr bounds, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumWindows(WindowCallback callback, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorCallback callback, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr w);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr w);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr w, uint cmd);
    [DllImport("user32.dll")] static extern int GetWindowLongW(IntPtr w, int index);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr w, out uint process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr w, StringBuilder text, int size);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr w, int attribute, out int value, int size);

    static bool Eligible(IntPtr w, out uint pid)
    {
        GetWindowThreadProcessId(w, out pid);
        return pid != Environment.ProcessId && pid != 0 && IsWindowVisible(w) && !IsIconic(w)
          && (GetWindowLongW(w, -20) & 0x80) == 0 && GetWindow(w, 4) == IntPtr.Zero
          && DwmGetWindowAttribute(w, 14, out var cloaked, 4) == 0 && cloaked == 0;
    }
    static MonitorInfo DisplayInfo(IntPtr monitor)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfo(monitor, ref info) ? info : default;
    }
    static List<Source> Discover()
    {
        var list = new List<Source>();
        var apps = new Dictionary<uint, (string name, string icon)>();
        EnumWindows((w, _) =>
        {
            if (!Eligible(w, out var pid)) return true;
            var buffer = new StringBuilder(256);
            if (GetWindowText(w, buffer, buffer.Capacity) == 0) return true;
            string title = buffer.ToString().Trim();
            if (title.Length == 0) return true;
            if (!apps.TryGetValue(pid, out var app))
            {
                app = ("Window", null);
                try
                {
                    using var proc = Process.GetProcessById((int)pid);
                    var name = proc.ProcessName;
                    if (name == "Blip Companion" || name == "ShellExperienceHost" || name == "SearchHost") return true;
                    app.name = char.ToUpperInvariant(name[0]) + name[1..];
                    var file = proc.MainModule?.FileName;
                    if (file != null && file.Length > 2 && file[1] == ':' && new System.IO.DriveInfo(file[..1]).DriveType == System.IO.DriveType.Fixed)
                    {
                        var product = FileVersionInfo.GetVersionInfo(file).ProductName;
                        if (!string.IsNullOrWhiteSpace(product) && product.Length <= 36 && !product.Contains("Operating System")) app.name = product;
                        using var icon = System.Drawing.Icon.ExtractAssociatedIcon(file);
                        if (icon != null)
                        {
                            using var bitmap = icon.ToBitmap();
                            using var stream = new System.IO.MemoryStream();
                            bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
                            app.icon = Convert.ToBase64String(stream.ToArray());
                        }
                    }
                }
                catch (Exception) { /* Protected processes may not expose executable metadata. */ }
                apps[pid] = app;
            }
            list.Add(new(w, pid, app.name, title, app.icon));
            return true;
        }, IntPtr.Zero);
        int n = 0;
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (m, dc, bounds, data) =>
        {
            var info = DisplayInfo(m);
            if (info.Device != null)
            {
                var a = info.Area;
                bool primary = (info.Flags & 1) != 0;
                list.Add(new(m, 0, "Display " + (++n), primary ? "Main display" : "Extended display", null, info.Device, a.Right - a.Left, a.Bottom - a.Top, primary));
            }
            return true;
        }, IntPtr.Zero);
        return list;
    }
    void ForgetSources() { generation++; choices.Clear(); }
    async Task ListSources()
    {
        ForgetSources();
        int request = generation;
#if CHECKUI
  var found=await Task.Run(SampleWindows);
#else
        var found = await Task.Run(Discover);
#endif
        if (request != generation || !live || Locked || !IsLoaded) return;
        choices = found;
        Post("sources", choices.Select(s => new { id = s.Key, display = s.Device != null, name = s.Name, title = s.Subtitle, icon = s.Icon, width = s.Width, height = s.Height, primary = s.Primary }));
    }
    GraphicsCaptureItem ChooseCapture(string key)
    {
        var selected = choices.Find(x => x.Key == key);
        ForgetSources();
        if (selected == null) throw new InvalidOperationException("Choose a source again.");
        var handle = selected.Handle;
        bool display = selected.Device != null;
        if (display)
        {
            var info = DisplayInfo(handle);
            if (info.Device != selected.Device || info.Area.Right - info.Area.Left != selected.Width || info.Area.Bottom - info.Area.Top != selected.Height)
                throw new InvalidOperationException("Display changed. Choose it again.");
        }
        else if (!Eligible(handle, out var pid) || pid != selected.ProcessId)
        {
            throw new InvalidOperationException("Window unavailable. Restore it and refresh.");
        }
        CaptureGeometry(display, handle, selected.Width, selected.Height);
        CaptureSourceHandle = handle;
        CaptureSourceIsDisplay = display;
        return CaptureItem(handle, display);
    }
    [DllImport("combase.dll")] static extern int WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string source, int length, out IntPtr handle);
    [DllImport("combase.dll")] static extern int WindowsDeleteString(IntPtr handle);
    [DllImport("combase.dll")] static extern int RoGetActivationFactory(IntPtr name, in Guid iid, out IntPtr factory);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateItem(IntPtr ptr, IntPtr handle, in Guid iid, out IntPtr item);
    static GraphicsCaptureItem CaptureItem(IntPtr handle, bool display)
    {
        const string cls = "Windows.Graphics.Capture.GraphicsCaptureItem";
        Marshal.ThrowExceptionForHR(WindowsCreateString(cls, cls.Length, out var name));
        IntPtr factory = IntPtr.Zero, obj = IntPtr.Zero;
        try
        {
            var iid = new Guid("3628e81b-3cac-4c60-b7f4-23ce0e0c3356");
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(name, in iid, out factory));
            // IGraphicsCaptureItemInterop, following IUnknown: CreateForWindow, CreateForMonitor.
            var slot = Marshal.ReadIntPtr(Marshal.ReadIntPtr(factory), (display ? 4 : 3) * IntPtr.Size);
            var create = Marshal.GetDelegateForFunctionPointer<CreateItem>(slot);
            var cap = new Guid("79c3f95b-31f7-4ec2-a464-632ef5d30760");
            Marshal.ThrowExceptionForHR(create(factory, handle, in cap, out obj));
            return WinRT.MarshalInterface<GraphicsCaptureItem>.FromAbi(obj);
        }
        finally
        {
            if (obj != IntPtr.Zero) Marshal.Release(obj);
            if (factory != IntPtr.Zero) Marshal.Release(factory);
            WindowsDeleteString(name);
        }
    }
}
