using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using Made23.Blip;
using Area = System.Drawing.Rectangle;

namespace BlipUI;
public partial class Main
{
    [DllImport("d3d11.dll", ExactSpelling = true)] static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr levels, uint count, uint version, out IntPtr device, out uint level, out IntPtr context);
    [DllImport("d3d11.dll", ExactSpelling = true)] static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgi, out IntPtr inspectable);
    static IDirect3DDevice NewDevice()
    {
        var hr = D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 32, IntPtr.Zero, 0, 7, out var dev, out _, out var context);
        if (hr < 0) hr = D3D11CreateDevice(IntPtr.Zero, 5, IntPtr.Zero, 32, IntPtr.Zero, 0, 7, out dev, out _, out context);
        Marshal.ThrowExceptionForHR(hr);
        IntPtr dxgi = IntPtr.Zero, inspect = IntPtr.Zero;
        try
        {
            var id = typeof(IDXGI).GUID;
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(dev, in id, out dxgi));
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out inspect));
            return WinRT.MarshalInterface<IDirect3DDevice>.FromAbi(inspect);
        }
        finally
        {
            if (inspect != IntPtr.Zero) Marshal.Release(inspect);
            if (dxgi != IntPtr.Zero) Marshal.Release(dxgi);
            Marshal.Release(context); Marshal.Release(dev);
        }
    }
    [Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c")] interface IDXGI { }

    static BitmapSource SolidPatch()
    {
        var b = new byte[] { 0, 0, 0, 255 };
        var img = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgr32, null, b, 4);
        img.Freeze();
        return img;
    }
    static readonly Lazy<BitmapSource> solidPatch = new(SolidPatch);

    static BitmapSource BuildPatch(byte[] full, int fw, int fh, Area r, int method)
    {
        int l = Math.Clamp(r.Left, 0, fw), t = Math.Clamp(r.Top, 0, fh);
        int ri = Math.Clamp(r.Right, l, fw), b = Math.Clamp(r.Bottom, t, fh);
        int cw = ri - l, ch = b - t;
        if (cw <= 0 || ch <= 0) return null;
        if (method == 2) return solidPatch.Value;
        var crop = new byte[cw * ch * 4];
        for (int row = 0; row < ch; row++)
            Buffer.BlockCopy(full, ((t + row) * fw + l) * 4, crop, row * cw * 4, cw * 4);
        Mask(crop, cw * 4, new Area(0, 0, cw, ch), method);
        var img = BitmapSource.Create(cw, ch, 96, 96, PixelFormats.Bgr32, null, crop, cw * 4);
        img.Freeze();
        return img;
    }

    static bool SamePatches(List<(int x, int y, int w, int h, BitmapSource img)> a, List<(int x, int y, int w, int h, BitmapSource img)> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            if (a[i].x != b[i].x || a[i].y != b[i].y || a[i].w != b[i].w || a[i].h != b[i].h || !ReferenceEquals(a[i].img, b[i].img)) return false;
        return true;
    }

    async Task StartLive(string key)
    {
        if (Locked) return;
        operation = new(); var ct = operation.Token; var cts = operation;
        GraphicsCaptureItem src = null;
        void End(GraphicsCaptureItem sender, object arg) { try { cts.Cancel(); } catch (ObjectDisposedException) { } }
        try
        {
            Post("busy", true);
            if (!GraphicsCaptureSession.IsSupported()) throw new Exception("Screen capture unavailable on this device.");
#if CHECKUI
            if (testSource != null)
            {
                src = testSource;
                CaptureSourceIsDisplay = false; CaptureSourceHandle = IntPtr.Zero;
                captureMapL = 0; captureMapT = 0; captureMapW = src.Size.Width; captureMapH = src.Size.Height;
            }
            else
#endif
            src = ChooseCapture(key);
            if (src == null || ct.IsCancellationRequested) return;
            src.Closed += End;
            await modelReady.WaitAsync(ct);
            await Task.Run(() => Detector.Value.ResetStaticCache(), ct);
            ct.ThrowIfCancellationRequested();
            var flags = (bool[])on.Clone();
            if (!flags.Any(v => v)) throw new Exception("Choose what to hide.");
            int method = style, timing = delay;
            bool sourceIsDisplay = CaptureSourceIsDisplay;
            IntPtr sourceHandle = CaptureSourceHandle;
            var opts = new Made23.Blip.BlipFilterOptions
            {
                HideSecrets = flags[0] || flags[1],
                HideFinancial = flags[2],
                HidePersonal = flags[3],
                HideQr = flags[4],
                HideStreet = flags[5],
                Mode = timing > 0 ? BlipMode.SafeLive : BlipMode.Instant
            };
            bool needOcr = !flags.All(v => v);
            using var device = NewDevice();
            var size = src.Size;
            if (size.Width <= 0 || size.Height <= 0) throw new Exception("The chosen source has no capture area.");
            if (size.Width * (long)size.Height > 10000000) throw new Exception("Choose a smaller window for Live.");
            using var frames = Direct3D11CaptureFramePool.CreateFreeThreaded(device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, size);
            using var session = frames.CreateCaptureSession(src);
            using var signal = new SemaphoreSlim(0, 1);
            void OnFrameArrived(Direct3D11CaptureFramePool s, object a)
            {
                try { if (signal.CurrentCount == 0) signal.Release(); } catch (SemaphoreFullException) { } catch (ObjectDisposedException) { }
            }
            frames.FrameArrived += OnFrameArrived;
            Post("title", sourceIsDisplay ? "Share your screen" : "Share your window");
            ShowLive();
            session.StartCapture();
            try
            {
                await Task.Run(async () =>
                {
                    var clock = Stopwatch.StartNew();
                    var tracker = new LiveMaskTracker(sourceIsDisplay);
                    var noTags = new List<(Area rect, int cat)>(0);
                    var tags = noTags;
                    Task<List<(Area rect, int cat)>> ocrTask = null;
                    long nextOcr = 0;
                    byte[] full = null, small = null;
                    ScalePlan plan = null;
                    int W = 0, H = 0, DW = 0, DH = 0;
                    long nextDue = 0;
                    var lastPatches = new List<(int x, int y, int w, int h, BitmapSource img)>();
                    IntPtr overlayMonitor = sourceIsDisplay ? sourceHandle : IntPtr.Zero;
                    long nextGeometry = 0;
                    int interval = 30;
                    try
                    {
                        while (!ct.IsCancellationRequested)
                        {
                            long now = clock.ElapsedMilliseconds;
                            if (now < nextDue)
                            {
                                // Keep the newest frames in the pool; at the due time we drain to the
                                // latest one instead of throwing frames away and waiting for the next.
                                int wait = (int)Math.Min(60, Math.Max(1, nextDue - now));
                                await signal.WaitAsync(wait, ct);
                                continue;
                            }
                            var frame = frames.TryGetNextFrame();
                            if (frame == null)
                            {
                                await signal.WaitAsync(20, ct);
                                continue;
                            }
                            try
                            {
                                for (int drain = 0; drain < 2; drain++)
                                {
                                    var newer = frames.TryGetNextFrame();
                                    if (newer == null) break;
                                    frame.Dispose();
                                    frame = newer;
                                }
                                var cs = frame.ContentSize;
                                if (cs.Width <= 0 || cs.Height <= 0) continue;
                                if (W == 0 || cs.Width != size.Width || cs.Height != size.Height)
                                {
                                    if (cs.Width * (long)cs.Height > 10000000) throw new Exception("Choose a smaller window for Live.");
                                    bool resize = W != 0;
                                    bool poolMismatch = cs.Width != size.Width || cs.Height != size.Height;
                                    if (resize)
                                    {
                                        tracker.Reset();
                                        if (ocrTask != null) { try { await ocrTask; } catch { } ocrTask = null; }
                                        tags = noTags; nextOcr = 0;
                                        try { Detector.Value.ResetStaticCache(); } catch { }
                                        if (lastPatches.Count > 0)
                                        {
                                            PushOverlayPatches(new List<(int, int, int, int, BitmapSource)>());
                                            lastPatches = new List<(int, int, int, int, BitmapSource)>();
                                        }
                                    }
                                    W = cs.Width; H = cs.Height;
                                    (DW, DH) = ScalePlan.Target(W, H);
                                    plan = new ScalePlan(W, H, DW, DH);
                                    full = GC.AllocateUninitializedArray<byte>(W * H * 4);
                                    small = GC.AllocateUninitializedArray<byte>(DW * DH * 4);
                                    interval = W * (long)H > 4_000_000 ? 50 : 30;
                                    if (poolMismatch)
                                    {
                                        frame.Dispose(); frame = null;
                                        size = cs;
                                        frames.Recreate(device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, size);
                                        continue;
                                    }
                                }
                                using var bmp = await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface);
                                if (bmp.PixelWidth != W || bmp.PixelHeight != H) continue;
                                bmp.CopyToBuffer(full.AsBuffer());
                            }
                            finally { frame?.Dispose(); }
                            long t1 = clock.ElapsedMilliseconds;
                            if (!sourceIsDisplay && sourceHandle != IntPtr.Zero && t1 >= nextGeometry)
                            {
                                nextGeometry = t1 + 250;
                                CaptureGeometry(false, sourceHandle, W, H);
                                var mon = MonitorFromWindow(sourceHandle, 2);
                                if (mon != IntPtr.Zero && mon != overlayMonitor)
                                {
                                    overlayMonitor = mon;
                                    UpdateOverlayMonitor(mon);
                                    lastPatches = new List<(int, int, int, int, BitmapSource)>();
                                }
                            }
                            plan.Downscale(full, small);
                            long t2 = clock.ElapsedMilliseconds;
                            if (needOcr)
                            {
                                if (ocrTask != null && ocrTask.IsCompleted)
                                {
                                    try { tags = await ocrTask; } catch { tags = noTags; }
                                    ocrTask = null;
                                }
                                if (ocrTask == null && t2 >= nextOcr)
                                {
                                    ocrTask = ReadLabels(small, DW, DH);
                                    nextOcr = t2 + 300;
                                }
                            }
                            var boxes = Detect(small, DW, DH, opts);
                            var shot = Regions(small, DW, DH, boxes, needOcr ? tags : noTags, false);
                            var detections = new List<(Area rect, int cat)>(shot.Masks.Count);
                            foreach (var (r, cat) in shot.Masks)
                                if (Active(cat, flags)) detections.Add((r, cat));
                            long nowMs = clock.ElapsedMilliseconds;
                            bool changed = tracker.Update(small, DW, DH, detections, nowMs);
                            var patches = tracker.Patches;
                            bool imagesDirty = changed;
                            for (int i = 0; i < patches.Count; i++)
                            {
                                var p = patches[i];
                                var fullRect = ScalePlan.ToSource(p.Rect, DW, DH, W, H);
                                if (fullRect.Width <= 0 || fullRect.Height <= 0) continue;
                                bool refresh = p.Image == null || p.ImageRect != fullRect;
                                if (!sourceIsDisplay && !refresh && method != 2 && nowMs >= p.NextRefreshMs)
                                {
                                    ulong h = LivePixels.HashRect(full, W, H, fullRect);
                                    if (h != p.ImageHash) refresh = true;
                                    p.NextRefreshMs = nowMs + 200;
                                }
                                if (refresh)
                                {
                                    var img = BuildPatch(full, W, H, fullRect, method);
                                    if (img == null) continue;
                                    p.Image = img; p.ImageRect = fullRect; imagesDirty = true;
                                    if (!sourceIsDisplay) p.ImageHash = LivePixels.HashRect(full, W, H, fullRect);
                                }
                            }
                            var current = new List<(int x, int y, int w, int h, BitmapSource img)>(patches.Count);
                            for (int i = 0; i < patches.Count; i++)
                            {
                                var p = patches[i];
                                if (p.Image is not BitmapSource img || p.ImageRect.Width <= 0) continue;
                                var r = p.ImageRect;
                                var (px, py, pw, ph) = OverlayMath.CaptureRectToScreen(captureMapL, captureMapT, captureMapW, captureMapH, W, H, r.Left, r.Top, r.Width, r.Height);
                                if (pw > 0 && ph > 0) current.Add((px, py, pw, ph, img));
                            }
                            if (imagesDirty || !SamePatches(lastPatches, current))
                            {
                                PushOverlayPatches(current);
                                lastPatches = current;
                            }
                            liveW = W; liveH = H; liveFrames++;
#if CHECKUI
                            if (testSource != null) seen.Add(patches.Count);
#endif
                            if (ct.IsCancellationRequested) break;
                            nextDue = clock.ElapsedMilliseconds + interval;
                        }
                    }
                    finally
                    {
                        if (ocrTask != null) { try { await ocrTask; } catch { } }
                    }
                }, ct);
            }
            finally { frames.FrameArrived -= OnFrameArrived; }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Fail(e); }
        finally
        {
            if (src != null) src.Closed -= End;
            try { HideLive(); } catch { }
            Post("reset"); EndJob();
        }
    }
}
