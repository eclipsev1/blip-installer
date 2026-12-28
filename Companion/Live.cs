using System;
using System.Diagnostics;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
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
    CoreWebView2SharedBuffer[] liveBufs = new CoreWebView2SharedBuffer[2];
    IntPtr[] livePtrs = new IntPtr[2];
    readonly int[] slotBusy = new int[2];
    int liveBufCap, liveGen;
    void AckLiveFrame(JsonElement msg)
    {
        if (msg.TryGetProperty("gen", out var gp) && gp.GetInt32() == Volatile.Read(ref liveGen) && msg.TryGetProperty("slot", out var sp))
        {
            int s = sp.GetInt32(); if ((uint)s < 2) Volatile.Write(ref slotBusy[s], 0);
        }
    }
    void ReleaseSharedBuffers()
    {
        Interlocked.Increment(ref liveGen);
        for (int i = 0; i < 2; i++)
        {
            livePtrs[i] = IntPtr.Zero;
            Volatile.Write(ref slotBusy[i], 0);
            liveBufs[i]?.Dispose();
            liveBufs[i] = null;
        }
        liveBufCap = 0;
    }
    void EnsureSharedBuffers(int needed)
    {
        if (needed <= liveBufCap && liveBufs[0] != null && liveBufs[1] != null) return;
        ReleaseSharedBuffers();
        var env = web.CoreWebView2.Environment;
        for (int i = 0; i < 2; i++)
        {
            liveBufs[i] = env.CreateSharedBuffer((ulong)needed);
            livePtrs[i] = liveBufs[i].Buffer;
        }
        liveBufCap = needed;
    }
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
            Post("title", "Share this window only");
            int myGen = Interlocked.Increment(ref liveGen);
            slotBusy[0] = slotBusy[1] = 0;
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
                                        size = s; RecyclePending(); pool.Clear(); Detector.Value.ResetStaticCache();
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
                                    if (ocrTask == null && (split || stamp >= nextOcr))
                                    {
                                        // ReadLabels copies into its own SoftwareBitmap before returning.
                                        ocrTask = ReadLabels(data, size.Width, size.Height); nextOcr = stamp + 120;
                                    }
                                    var boxes = Detect(data, size.Width, size.Height, opts);
                                    if (extra == null || split) { extra = await ocrTask; ocrTask = null; }
                                    // Never use a stale label to unmask an SDK detection.
                                    var shot = Regions(data, size.Width, size.Height, boxes, split ? extra : new());
                                    if (!split) foreach (var (r, k) in extra)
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
                            var masks = new List<Area>(readyShot.Masks.Count);
                            foreach (var (r, cat) in readyShot.Masks) if (Active(cat, on)) masks.Add(r);
                            foreach (var item in pending) foreach (var (r, cat) in item.shot.Masks)
                                    if (Active(cat, on) && !masks.Exists(v => v.Contains(r))) masks.Add(r);
#if CHECKUI
       if(testSource!=null){seen.Add(masks.Count);}
#endif
                            int outW = readyShot.W;
                            int outH = readyShot.H;
                            int outBytes = outW * outH * 4;
                            if (outBytes > liveBufCap)
                            {
                                await Dispatcher.InvokeAsync(() => { if (!ct.IsCancellationRequested) { EnsureSharedBuffers(outBytes); myGen = Volatile.Read(ref liveGen); } });
                                if (ct.IsCancellationRequested) { pool.Enqueue(readyShot.Pixels); break; }
                            }
                            int slot = Interlocked.CompareExchange(ref slotBusy[0], 1, 0) == 0 ? 0
                                    : Interlocked.CompareExchange(ref slotBusy[1], 1, 0) == 0 ? 1 : -1;
                            if (slot >= 0)
                            {
                                foreach (var r in masks) Mask(readyShot.Pixels, 4 * outW, r, style);
                                Marshal.Copy(readyShot.Pixels, 0, livePtrs[slot], outBytes);
                                int g = myGen;
                                string metaJson = $"{{\"w\":{outW},\"h\":{outH},\"slot\":{slot},\"gen\":{g}}}";
                                _ = Dispatcher.InvokeAsync(() =>
                                {
                                    if (!ct.IsCancellationRequested && g == Volatile.Read(ref liveGen) && liveBufs[slot] != null)
                                        web.CoreWebView2.PostSharedBufferToScript(liveBufs[slot], CoreWebView2SharedBufferAccess.ReadOnly, metaJson);
                                    else if (g == Volatile.Read(ref liveGen))
                                        Volatile.Write(ref slotBusy[slot], 0);
                                });
                            }
                            pool.Enqueue(readyShot.Pixels);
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
            ReleaseSharedBuffers();
            Post("reset"); EndJob();
        }
    }
}
