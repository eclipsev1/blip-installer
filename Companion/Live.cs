using System;
using System.Diagnostics;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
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
    async Task StartLive(string key)
    {
        if (Locked) return;
        operation = new(); var ct = operation.Token;
        GraphicsCaptureItem src = null;
        var cts = operation;
        void End(GraphicsCaptureItem sender, object arg) { try { cts.Cancel(); } catch (ObjectDisposedException) { } }
        try
        {
            Post("busy", true);
            if (!GraphicsCaptureSession.IsSupported()) throw new Exception("Screen capture unavailable on this device.");
#if CHECKUI
   if(testSource!=null) src=testSource; else
#endif
            src = ChooseCapture(key);
            if (src == null || ct.IsCancellationRequested) return;
            src.Closed += End;
            await modelReady.WaitAsync(ct); await Task.Run(() => Detector.Value.ResetStaticCache(), ct);
            ct.ThrowIfCancellationRequested();
            var opts = new Made23.Blip.BlipFilterOptions
            {
                HideSecrets = on[0] || on[1],
                HideFinancial = on[2],
                HidePersonal = on[3],
                HideQr = on[4],
                HideStreet = on[5],
                Mode = delay > 0 ? BlipMode.SafeLive : BlipMode.Instant
            };
            using var device = NewDevice();
            var size = src.Size;
            // Use 3 pool buffers so capture continues while reading back the latest frame.
            using var frames = Direct3D11CaptureFramePool.CreateFreeThreaded(device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 3, size);
            using var session = frames.CreateCaptureSession(src);
            using var signal = new SemaphoreSlim(0, 1);
            void OnFrameArrived(Direct3D11CaptureFramePool s, object a)
            {
                if (signal.CurrentCount == 0) try { signal.Release(); } catch (SemaphoreFullException) { } catch (ObjectDisposedException) { }
            }
            frames.FrameArrived += OnFrameArrived;
            Post("title", "Share your screen");
            ShowLive();
            session.StartCapture();
            try
            {
                await Task.Run(async () =>
                {
                    var pending = new Queue<(long at, Shot shot)>();
                    var pool = new ConcurrentQueue<byte[]>();
                    var clock = Stopwatch.StartNew();
                    byte[] data = null;
                    Task<List<(Area rect, int cat)>> ocrTask = null;
                    List<(Area rect, int cat)> extra = null;
                    var noTags = new List<(Area rect, int cat)>(0);
                    var latches = new List<MaskLatch>();
                    long nextOcr = 0;
                    // Windows OCR supplements the SDK. Only a split secrets/passwords policy needs a fresh classification every frame.
                    bool split = on[0] != on[1];
                    void RecyclePending() { while (pending.Count > 0) pool.Enqueue(pending.Dequeue().shot.Pixels); }
                    try
                    {
                        while (!ct.IsCancellationRequested)
                        {
                            var frame = frames.TryGetNextFrame();
                            bool received = frame != null;
                            if (frame != null)
                            {
                                // Never replay stale capture backlog. The Extra Safe queue below holds analyzed frames only.
                                for (int drain = 0; drain < 2; drain++)
                                {
                                    var newer = frames.TryGetNextFrame();
                                    if (newer == null) break;
                                    frame.Dispose();
                                    frame = newer;
                                }
                            }
                            long stamp = clock.ElapsedMilliseconds;
                            Shot readyShot = null;
                            if (frame != null)
                            {
                                try
                                {
                                    var s = frame.ContentSize;
                                    if (s.Width != size.Width || s.Height != size.Height)
                                    {
                                        if (s.Width <= 0 || s.Height <= 0) continue;
                                        size = s; RecyclePending(); pool.Clear(); latches.Clear(); Detector.Value.ResetStaticCache();
                                        if (ocrTask != null) await ocrTask;
                                        ocrTask = null; extra = null; nextOcr = 0;
                                        frame.Dispose(); frame = null;
                                        frames.Recreate(device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 3, size); continue;
                                    }
                                    if (size.Width * (long)size.Height > 10000000) throw new Exception("Choose a smaller window for Live.");
                                    using var bmp = await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface);
                                    if (bmp.PixelWidth != size.Width || bmp.PixelHeight != size.Height) continue;
                                    int byteCount = size.Width * size.Height * 4;
                                    if (data == null || data.Length != byteCount) data = GC.AllocateUninitializedArray<byte>(byteCount);
                                    bmp.CopyToBuffer(data.AsBuffer());
                                    frame.Dispose(); frame = null;
                                    if (ocrTask != null && ocrTask.IsCompleted)
                                    {
                                        extra = await ocrTask; ocrTask = null;
                                    }
                                    if (ocrTask == null && (stamp >= nextOcr || extra == null))
                                    {
                                        // ReadLabels copies into its own SoftwareBitmap before returning.
                                        // Keep one OCR pass in flight; never block every live frame on it,
                                        // even when secrets/passwords use separate toggles.
                                        ocrTask = ReadLabels(data, size.Width, size.Height); nextOcr = stamp + 120;
                                    }
                                    var boxes = Detect(data, size.Width, size.Height, opts);
                                    if (extra == null && ocrTask != null) { extra = await ocrTask; ocrTask = null; }
                                    var tags = extra ?? noTags;
                                    // Never use a stale label to unmask an SDK detection.
                                    var shot = Regions(data, size.Width, size.Height, boxes, split ? tags : noTags);
                                    if (!split) foreach (var (r, k) in tags)
                                        {
                                            if (k == 4 || !on[k]) continue;
                                            var rect = Area.Intersect(new Area(0, 0, size.Width, size.Height), Area.Inflate(r, 4, 3));
                                            if (rect.Width > 0 && rect.Height > 0) shot.Masks.Add((rect, k));
                                        }
                                    var view = PreviewShot(shot, pool);
                                    if (delay == 0) readyShot = view;
                                    else { if (pending.Count >= 32) pool.Enqueue(view.Pixels); else pending.Enqueue((stamp, view)); }
                                }
                                finally { frame?.Dispose(); }
                            }
                            if (readyShot == null)
                            {
                                if (pending.Count == 0 || clock.ElapsedMilliseconds - pending.Peek().at < delay)
                                {
                                    if (!received)
                                    {
                                        int waitMs = pending.Count > 0 ? Math.Clamp(delay - (int)(clock.ElapsedMilliseconds - pending.Peek().at), 1, 20) : 50;
                                        await signal.WaitAsync(waitMs, ct);
                                    }
                                    continue;
                                }
                                readyShot = pending.Dequeue().shot;
                                while (pending.Count > 0 && clock.ElapsedMilliseconds - pending.Peek().at >= delay)
                                {
                                    pool.Enqueue(readyShot.Pixels);
                                    readyShot = pending.Dequeue().shot;
                                }
                            }
                            int outW = readyShot.W;
                            int outH = readyShot.H;
                            var detected = new List<(Area r, int cat)>(readyShot.Masks.Count);
                            foreach (var (r, cat) in readyShot.Masks) if (Active(cat, on)) detected.Add((r, cat));
                            foreach (var item in pending) foreach (var (r, cat) in item.shot.Masks)
                                    if (Active(cat, on) && !detected.Exists(v => v.r.Contains(r))) detected.Add((r, cat));
                            var masks = new List<Area>(detected.Count);
                            var matched = new List<MaskLatch>(detected.Count);
                            var cover = new List<Area>(detected.Count + latches.Count);
                            foreach (var d in detected) cover.Add(d.r);
                            foreach (var l in latches) cover.Add(l.Rect);
                            foreach (var (r, cat) in detected)
                            {
                                masks.Add(r);
                                MaskLatch match = null;
                                foreach (var l in latches)
                                    if (l.Rect.IntersectsWith(r) && !matched.Contains(l)) { match = l; break; }
                                if (match == null) { match = new MaskLatch(); latches.Add(match); }
                                match.Rect = r; match.Cat = cat;
                                match.Ring = OverlayLatch.SampleRing(readyShot.Pixels, outW, outH, r, cover, out match.RingValid);
                                matched.Add(match);
                            }
                            // The overlay is part of the real screen, so the next captured frame shows the
                            // masked patch instead of the text. Keep each patch latched while the pixels
                            // around it stay put; drop it as soon as the surroundings change so the text
                            // can be detected again at its new position. Pixels under any other patch are
                            // ignored so adjacent patches do not invalidate each other.
                            for (int i = latches.Count - 1; i >= 0; i--)
                            {
                                var l = latches[i];
                                if (matched.Contains(l)) continue;
                                if (detected.Exists(d => d.r.IntersectsWith(l.Rect))) { latches.RemoveAt(i); continue; }
                                var ring = OverlayLatch.SampleRing(readyShot.Pixels, outW, outH, l.Rect, cover, out var ringValid);
                                if (OverlayLatch.Difference(l.Ring, l.RingValid, ring, ringValid) >= OverlayLatch.ChangeThreshold) latches.RemoveAt(i);
                            }
                            foreach (var l in latches)
                                if (!masks.Exists(m => m.Contains(l.Rect))) masks.Add(l.Rect);
#if CHECKUI
       if(testSource!=null){seen.Add(masks.Count);}
#endif
                            foreach (var r in masks) Mask(readyShot.Pixels, 4 * outW, r, style);
                            var patches = new List<(int x, int y, int w, int h, BitmapSource img)>();
                            foreach (var r in masks)
                            {
                                var cl = Area.Intersect(new Area(0, 0, outW, outH), r);
                                if (cl.Width <= 0 || cl.Height <= 0) continue;
                                var crop = new byte[cl.Width * cl.Height * 4];
                                for (int row = 0; row < cl.Height; row++)
                                    Buffer.BlockCopy(readyShot.Pixels, ((cl.Top + row) * outW + cl.Left) * 4, crop, row * cl.Width * 4, cl.Width * 4);
                                var patch = BitmapSource.Create(cl.Width, cl.Height, 96, 96, PixelFormats.Bgra32, null, crop, cl.Width * 4);
                                patch.Freeze();
                                var (px, py, pw, ph) = OverlayMath.CaptureRectToScreen(captureMapL, captureMapT, captureMapW, captureMapH, outW, outH, cl.Left, cl.Top, cl.Width, cl.Height);
                                if (pw > 0 && ph > 0) patches.Add((px, py, pw, ph, patch));
                            }
                            PushOverlayPatches(patches);
                            QueueLiveFrame(readyShot.Pixels, outW, outH);
                            pool.Enqueue(readyShot.Pixels);
                            if (ct.IsCancellationRequested) break;
                        }
                    }
                    finally { RecyclePending(); pool.Clear(); if (ocrTask != null) await ocrTask; }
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
