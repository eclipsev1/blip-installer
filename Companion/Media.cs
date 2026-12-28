using System;
using System.Linq;
using System.Threading;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

using Made23.Blip;
using Windows.Media.Ocr;
using Windows.Graphics.Imaging;
using Bitmap = System.Drawing.Bitmap;
using Area = System.Drawing.Rectangle;
using PixelFormat = System.Drawing.Imaging.PixelFormat;

namespace BlipUI;
record Shot(int W, int H, byte[] Pixels, List<(Area rect, int cat)> Masks);
record Info(int W, int H, double Rate, double Duration, string RateText);
public partial class Main
{
    Shot first;
    Info meta;
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static readonly Lazy<BlipDetector> Detector = new(() =>
    {
        var root = Environment.GetEnvironmentVariable("FEATHER_BLIP_MODELS_DIR") ??
          Path.Combine(Boot.Engine, "models");
        if (!Directory.Exists(root)) throw new Exception("Install the Blip models before opening a video.");
        DmlNativeLoader.EnsureInstalled(Boot.Engine);
        var sdk = new BlipDetector(root);
        return sdk;
    });
    static Process Start(string tool, params string[] args)
    {
        var info = new ProcessStartInfo { FileName = RuntimeStore.Tool(tool), UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardInput = true, RedirectStandardError = false };
        foreach (var a in args) info.ArgumentList.Add(a);
        return Process.Start(info);
    }
    static void Kill(Process p) { try { if (!p.HasExited) p.Kill(true); } catch { } }
    static Info Probe(string path, CancellationToken ct = default)
    {
        using var p = Start("ffprobe", "-v", "error", "-select_streams", "v:0", "-show_entries", "stream=width,height,avg_frame_rate:stream_side_data=rotation:format=duration", "-of", "json", path);
        using var stop = ct.Register(() => Kill(p));
        var json = p.StandardOutput.ReadToEnd(); p.WaitForExit(); ct.ThrowIfCancellationRequested();
        if (p.ExitCode != 0 || string.IsNullOrWhiteSpace(json)) throw new IOException("Cannot open this video. Try an MP4 or MOV file.");
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.GetProperty("streams").GetArrayLength() == 0) throw new IOException("No video track found.");
        var s = doc.RootElement.GetProperty("streams")[0]; int w = s.GetProperty("width").GetInt32(), h = s.GetProperty("height").GetInt32();
        if (s.TryGetProperty("side_data_list", out var sides)) foreach (var side in sides.EnumerateArray()) if (side.TryGetProperty("rotation", out var a) && Math.Abs(a.GetInt32()) % 180 == 90) (w, h) = (h, w);
        if (w <= 0 || h <= 0 || w * (long)h > 10000000) throw new Exception("Choose a video up to 4K.");
        var rate = s.GetProperty("avg_frame_rate").GetString(); var n = rate.Split('/'); double fps = double.Parse(n[0], Inv) / double.Parse(n[1], Inv);
        if (!(fps > 0 && fps <= 120)) { rate = "30"; fps = 30; }
        double len = 0;
        if (doc.RootElement.TryGetProperty("format", out var fmt) && fmt.TryGetProperty("duration", out var duration))
            double.TryParse(duration.GetString(), NumberStyles.Float, Inv, out len);
        return new(w + (w & 1), h + (h & 1), fps, len, rate);
    }
    static Process Reader(string path, Info m, bool once) => Start("ffmpeg", "-v", "error", "-nostdin", "-threads", "2", "-i", path, "-map", "0:v:0", "-vf", $"pad={m.W}:{m.H},fps={m.RateText}", "-frames:v", once ? "1" : "2147483647", "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1");
    static byte[] ReadFrame(Stream stream, int w, int h, byte[] reuse = null)
    {
        byte[] bytes = reuse ?? GC.AllocateUninitializedArray<byte>(w * h * 4); int n = stream.ReadAtLeast(bytes, bytes.Length, false);
        return n == 0 ? null : n == bytes.Length ? bytes : throw new IOException("Video frame incomplete.");
    }
    // The installed SDK returns rectangles only. OCR nearby labels locally for optional category filtering.
    // Unclassified detections stay covered when any category is enabled.
    static OcrEngine ocr;
    static SoftwareBitmap ocrBmp;
    static int ocrW, ocrH;
    static int Category(string text)
    {
        string t = text.ToLowerInvariant();
        if (Regex.IsMatch(t, @"api.?key|token|secret|bearer|sk[-_]|private key|access.key")) return 0;
        if (Regex.IsMatch(t, @"password|passcode|otp|2fa|pin code|one.time|verification code|security code")) return 1;
        if (Regex.IsMatch(t, @"card|bank|iban|routing|cvv|account no|(?:\d[ -]?){15,19}")) return 2;
        if (Regex.IsMatch(t, @"\b(street|avenue|boulevard|lane|road|drive|plaza|highway|street sign)\b")) return 5;
        if (Regex.IsMatch(t, @"@|\be-?mail\b|\bphone\b|\bname\b|\baddress\b|\bpassport\b|mobile|contact|ssn|\bid\b")) return 3;
        if (Regex.IsMatch(t, @"\bqr\b")) return 4;
        return -1;
    }
#if CHECKUI
 static double dmlMs,ocrMs;
#endif
    static async Task<List<(Area rect, int cat)>> ReadLabels(byte[] raw, int w, int h)
    {
#if CHECKUI
  var watch=Stopwatch.StartNew();
#endif
        var tags = new List<(Area rect, int cat)>();
        {
            try
            {
                ocr ??= OcrEngine.TryCreateFromUserProfileLanguages();
                if (ocr != null && Math.Max(w, h) <= OcrEngine.MaxImageDimension)
                {
                    if (ocrBmp == null || ocrW != w || ocrH != h) { ocrBmp?.Dispose(); ocrBmp = new SoftwareBitmap(BitmapPixelFormat.Bgra8, w, h, BitmapAlphaMode.Ignore); ocrW = w; ocrH = h; }
                    ocrBmp.CopyFromBuffer(raw.AsBuffer());
                    var result = await ocr.RecognizeAsync(ocrBmp).AsTask().ConfigureAwait(false);
                    foreach (var l in result.Lines)
                    {
                        int cat = Category(l.Text); if (cat < 0 || l.Words.Count == 0) continue;
                        var a = l.Words.Select(z => z.BoundingRect).ToArray();
                        tags.Add((Area.FromLTRB((int)a.Min(z => z.Left), (int)a.Min(z => z.Top), (int)a.Max(z => z.Right), (int)a.Max(z => z.Bottom)), cat));
                    }
                }
            }
            catch (Exception) { }
        }
#if CHECKUI
  ocrMs+=watch.Elapsed.TotalMilliseconds;
#endif
        return tags;
    }
    static Shot Analyze(byte[] raw, int w, int h, bool[] enabled = null)
    {
        var labels = ReadLabels(raw, w, h);
        var opts = enabled == null ? Made23.Blip.BlipFilterOptions.AllPrivacy : new Made23.Blip.BlipFilterOptions
        {
            HideSecrets = enabled[0] || enabled[1],
            HideFinancial = enabled[2],
            HidePersonal = enabled[3],
            HideQr = enabled[4],
            HideStreet = enabled[5]
        };
        opts.Mode = BlipMode.Video;
        var boxes = Detect(raw, w, h, opts);
        return Regions(raw, w, h, boxes, labels.GetAwaiter().GetResult());
    }
    static List<Area> Detect(byte[] raw, int w, int h, Made23.Blip.BlipFilterOptions opts)
    {
#if CHECKUI
  var timer=Stopwatch.StartNew();
#endif
        var mem = GCHandle.Alloc(raw, GCHandleType.Pinned);
        List<Area> boxes;
        try
        {
            using var bitmap = new Bitmap(w, h, w * 4, PixelFormat.Format32bppArgb, mem.AddrOfPinnedObject());
            boxes = Detector.Value.Detect(bitmap, opts);
        }
        finally { mem.Free(); }
#if CHECKUI
  dmlMs+=timer.Elapsed.TotalMilliseconds;timer.Restart();
#endif
        return boxes;
    }
    static Shot Regions(byte[] raw, int w, int h, List<Area> boxes, List<(Area rect, int cat)> tags, bool tagsAsMasks = true)
    {

        var regions = new List<(Area, int)>();
        foreach (var box in boxes)
        {
            var area = Area.Intersect(new Area(0, 0, w, h), Area.Inflate(box, 2, 2));
            if (area.Width < 1 || area.Height < 1) continue;
            int type = -1, best = 0;
            foreach (var t in tags) { var ix = Area.Intersect(t.rect, area); int size = ix.Width * ix.Height; if (size > best) { best = size; type = t.cat; } }
            if (type < 0 && area.Width > 24 && Math.Abs(area.Height - area.Width) < .09 * area.Width) type = 4;
            regions.Add((area, type));
        }
        if (tagsAsMasks) foreach (var item in tags)
        {
            if (item.cat == 4) continue;
            var zone = Area.Intersect(new Area(0, 0, w, h), Area.Inflate(item.rect, 4, 3));
            if (zone.Width > 0 && zone.Height > 0 && !regions.Any(r => r.Item1.Contains(zone))) regions.Add((zone, item.cat));
        }
        return new Shot(w, h, raw, regions);
    }
    static bool Active(int cat, bool[] filter) => cat < 0 ? filter.Any(v => v) : filter[cat];
    static void Mask(byte[] data, int stride, Area b, int method)
    {
        if (method == 2)
        {
            for (int y = b.Top; y < b.Bottom; y++) for (int i = y * stride + b.Left * 4; i < y * stride + b.Right * 4; i += 4) data[i] = data[i + 1] = data[i + 2] = 0;
            return;
        }
        int cell = Math.Clamp(b.Height / 2, 9, 32);
        if (method == 1)
        {
            for (int y = b.Top; y < b.Bottom; y += cell) for (int x = b.Left; x < b.Right; x += cell)
                {
                    int r = Math.Min(b.Right, x + cell), d = Math.Min(b.Bottom, y + cell), count = (r - x) * (d - y);
                    for (int c = 0; c < 3; c++)
                    {
                        int sum = 0; for (int j = y; j < d; j++) for (int i = x; i < r; i++) sum += data[j * stride + i * 4 + c];
                        byte v = (byte)(sum / count); for (int j = y; j < d; j++) for (int i = x; i < r; i++) data[j * stride + i * 4 + c] = v;
                    }
                }
            return;
        }
        int rad = Math.Clamp(b.Height / 3, 7, 44); byte[] tmp = new byte[Math.Max(b.Width, b.Height)];
        void Pass(int start, int skip, int length)
        {
            int sum = 0, lo = 0, hi = 0;
            for (int k = 0; k < length; k++)
            {
                while (hi < length && hi <= k + rad) sum += data[start + skip * hi++];
                while (lo < k - rad) sum -= data[start + skip * lo++];
                tmp[k] = (byte)(sum / (hi - lo));
            }
            for (int k = 0; k < length; k++) data[start + k * skip] = tmp[k];
        }
        for (int t = 0; t < 2; t++) for (int c = 0; c < 3; c++)
            {
                for (int j = b.Top; j < b.Bottom; j++) Pass(j * stride + b.Left * 4 + c, 4, b.Width);
                for (int i = b.Left; i < b.Right; i++) Pass(b.Top * stride + i * 4 + c, stride, b.Height);
            }
    }
    static BitmapSource Photo(Shot frame, bool[] opts, int method)
    {
        var data = (byte[])frame.Pixels.Clone();
        foreach (var (b, cat) in frame.Masks) if (Active(cat, opts)) Mask(data, frame.W * 4, b, method);
        var src = BitmapSource.Create(frame.W, frame.H, 96, 96, PixelFormats.Bgr32, null, data, frame.W * 4);
        BitmapSource display = src;
        if (frame.W > 1440) { double k = 1440.0 / frame.W; display = new TransformedBitmap(src, new ScaleTransform(k, k)); }
        display.Freeze(); return display;
    }
    // Keep the full resolution input for detection. Hold only preview-sized pixels for delayed playback.
    static Shot PreviewShot(Shot shot, ConcurrentQueue<byte[]> pool)
    {
        double scale = Math.Min(1, Math.Sqrt(1280d * 720 / (shot.W * shot.H)));
        int w = Math.Max(1, (int)(shot.W * scale)), h = Math.Max(1, (int)(shot.H * scale));
        if (!pool.TryDequeue(out var rgba) || rgba.Length != w * h * 4) rgba = GC.AllocateUninitializedArray<byte>(w * h * 4);
        var src = MemoryMarshal.Cast<byte, uint>(shot.Pixels);
        var dst = MemoryMarshal.Cast<byte, uint>(rgba);
        Span<int> columns = w <= 4096 ? stackalloc int[w] : new int[w];
        for (int x = 0; x < w; x++) columns[x] = (int)((x + .5) * shot.W / w);
        for (int y = 0; y < h; y++)
        {
            int start = (int)((y + .5) * shot.H / h) * shot.W;
            for (int x = 0; x < w; x++)
            {
                uint c = src[start + columns[x]];
                dst[y * w + x] = 0xff000000u | (c & 0x00ffffffu);
            }
        }
        if (w != shot.W || h != shot.H)
        {
            for (int i = 0; i < shot.Masks.Count; i++)
            {
                var (r, cat) = shot.Masks[i];
                shot.Masks[i] = (Area.FromLTRB((int)Math.Floor(r.Left * (double)w / shot.W), (int)Math.Floor(r.Top * (double)h / shot.H),
                 (int)Math.Ceiling(r.Right * (double)w / shot.W), (int)Math.Ceiling(r.Bottom * (double)h / shot.H)), cat);
            }
        }
        return new Shot(w, h, rgba, shot.Masks);
    }
    void Encode(string path, string dest, Info m, int history, bool[] opts, int method, CancellationToken ct)
    {
        string temp = Path.Combine(Path.GetDirectoryName(dest), ".blip-" + Guid.NewGuid().ToString("N") + ".mp4");
        try
        {
            int lag = (int)Math.Round(history * m.Rate / 1000);
            // Large clips retain just the detection rectangles. A second decoder supplies the delayed pixels.
            bool reread = (long)(lag + 1) * m.W * m.H * 4 > 320_000_000;
            using var a = Reader(path, m, false);
            using var delayed = reread ? Reader(path, m, false) : null;
            using var b = Start("ffmpeg", "-v", "error", "-nostdin", "-f", "rawvideo", "-pix_fmt", "bgra", "-s", $"{m.W}x{m.H}", "-r", m.RateText, "-i", "pipe:0", "-i", path, "-map", "0:v", "-map", "1:a?", "-c:a", "copy", "-c:v", "libx264", "-crf", "17", "-threads", "3", "-preset", "veryfast", "-pix_fmt", "yuv420p", "-movflags", "+faststart", temp);
            void Stop() { Kill(a); Kill(b); if (delayed != null) Kill(delayed); }
            using var stop = ct.Register(Stop);
            try
            {
                Detector.Value.ResetStaticCache();
                var writer = b.StandardInput.BaseStream; var input = a.StandardOutput.BaseStream;
                int total = Math.Max(1, (int)Math.Round(m.Rate * m.Duration)), n = 0;
#if CHECKUI
    dmlMs=ocrMs=0;
#endif
                var clock = Stopwatch.StartNew(); long nextPreview = 0;
                int scanned = 0, reported = -1;
                void Report()
                {
                    int pct = (int)Math.Min(99, (scanned * .8 + n * .2) * 100 / total);
                    if (reported == pct) return;
                    reported = pct;
                    Dispatcher.InvokeAsync(() => { if (!ct.IsCancellationRequested && operation?.Token == ct) Post("progress", pct); });
                }
                var q = new Queue<Shot>();
                var recycled = new ConcurrentQueue<byte[]>();
                // Keep encoding and decoding off the inference thread, with bounded memory and backpressure.
                using var stopWork = CancellationTokenSource.CreateLinkedTokenSource(ct);
                using var ready = new BlockingCollection<byte[]>(2);
                using var rendered = new BlockingCollection<byte[]>(2);
                var readerTask = Task.Run(() =>
                {
                    try
                    {
                        while (!stopWork.IsCancellationRequested)
                        {
                            recycled.TryDequeue(out var buffer);
                            var fresh = ReadFrame(input, m.W, m.H, buffer);
                            if (fresh == null) break;
                            ready.Add(fresh, stopWork.Token);
                        }
                    }
                    finally { ready.CompleteAdding(); }
                });
                var writerTask = Task.Run(() =>
                {
                    try
                    {
                        foreach (var pixels in rendered.GetConsumingEnumerable(stopWork.Token))
                        {
                            writer.Write(pixels);
                            recycled.Enqueue(pixels);
                        }
                    }
                    catch { stopWork.Cancel(); throw; }
                });
                try
                {
                    void Emit()
                    {
                        ct.ThrowIfCancellationRequested(); var frame = q.Dequeue();
                        byte[] pixels = frame.Pixels ?? ReadFrame(delayed.StandardOutput.BaseStream, m.W, m.H) ?? throw new IOException("Decoded video ended unexpectedly.");
                        var masks = frame.Masks.Where(t => Active(t.cat, opts)).Select(t => t.rect).ToList();
                        foreach (var future in q) foreach (var (x, k) in future.Masks)
                            {
                                if (Active(k, opts) && !masks.Any(r => r.Contains(x))) masks.Add(x);
                            }
                        foreach (var r in masks) Mask(pixels, m.W * 4, r, method);
                        n++; Report();
                        if (clock.ElapsedMilliseconds >= nextPreview)
                        {
                            nextPreview = clock.ElapsedMilliseconds + 180;
                            var src = BitmapSource.Create(m.W, m.H, 96, 96, PixelFormats.Bgr32, null, pixels, m.W * 4);
                            double scale = Math.Min(1, 800d / m.W);
                            var image = new TransformedBitmap(src, new ScaleTransform(scale, scale)); image.Freeze();
                            string encoded = EncodeJpeg(image);
                            Dispatcher.InvokeAsync(() => { if (!ct.IsCancellationRequested && operation?.Token == ct) Post("scanFrame", encoded); });
                        }
                        rendered.Add(pixels, stopWork.Token);
                    }
                    Report();
                    foreach (var bytes in ready.GetConsumingEnumerable(stopWork.Token))
                    {
                        var shot = Analyze(bytes, m.W, m.H, opts);
                        q.Enqueue(reread ? shot with { Pixels = null } : shot);
                        if (reread) recycled.Enqueue(bytes);
                        scanned++; Report();
                        if (q.Count > lag) Emit();
                    }
                    readerTask.GetAwaiter().GetResult();
                    while (q.Count > 0) Emit();
                    rendered.CompleteAdding(); writerTask.GetAwaiter().GetResult();
                }
                catch
                {
                    stopWork.Cancel(); Stop();
                    try { Task.WaitAll(readerTask, writerTask); } catch (AggregateException) { }
                    ct.ThrowIfCancellationRequested();
                    if (writerTask.IsFaulted) throw new IOException("Unable to write MP4. Check free space and audio compatibility.");
                    throw;
                }
                Dispatcher.InvokeAsync(() => { if (!ct.IsCancellationRequested && operation?.Token == ct) Post("phase", "Saving MP4…"); });
                b.StandardInput.Close(); a.WaitForExit(); b.WaitForExit(); delayed?.WaitForExit(); ct.ThrowIfCancellationRequested();
                if (a.ExitCode != 0 || b.ExitCode != 0 || delayed?.ExitCode > 0 || n == 0) throw new IOException("Export failed. Check video and audio compatibility with MP4.");
                var output = Probe(temp, ct);
                if (output.W != m.W || output.H != m.H || Math.Abs(output.Duration - n / m.Rate) > Math.Max(1.0, Math.Abs(m.Duration - n / m.Rate) + .15))
                    throw new IOException("Output duration or dimensions did not match. Original kept.");
                ct.ThrowIfCancellationRequested();
                File.Move(temp, dest, !commandExport);
#if CHECKUI
    File.AppendAllText("timing.log",$"{n} frames {clock.ElapsedMilliseconds} ms dml={dmlMs:F1} ocr={ocrMs:F1}\n");
#endif
            }
            finally { Stop(); }
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
