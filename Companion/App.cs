using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Loader;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Shell;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Web.WebView2.Core;
using Made23.Blip;
namespace BlipUI;
static class Boot
{
    public static string Engine { get; private set; }
    [STAThread]
    static void Main(string[] args)
    {
        try
        {
            if (Installer.Dispatch(args)) return;
            if (args.Length == 0 && Installer.IsInstalledCopy && CompanionUpdater.TryUpdateAndRestart(Environment.ProcessPath!)) return;
            Engine = RuntimeStore.Prepare();
            if (Engine == null) return;
        }
        catch (Exception ex) { Environment.ExitCode = 1; MessageBox.Show(ex.GetBaseException().Message, "Blip"); return; }
        AssemblyLoadContext.Default.Resolving += (ctx, id) =>
        {
            if (id.Name is not ("Microsoft.Web.WebView2.Wpf" or "Microsoft.Web.WebView2.Core" or "Made23.Blip" or "Microsoft.ML.OnnxRuntime" or "System.Numerics.Tensors" or "Microsoft.Windows.SDK.NET" or "WinRT.Runtime")) return null;
            string f = Path.Combine(Engine, id.Name + ".dll");
            if (!File.Exists(f)) return null;
            var a = ctx.LoadFromAssemblyPath(f);
            if (id.Name == "Made23.Blip") ctx.ResolvingUnmanagedDll += (asm, name) =>
            {
                if (asm != a || !new[] { "blip_text_fast", "blip_pareto_core" }.Contains(Path.GetFileNameWithoutExtension(name))) return IntPtr.Zero;
                return NativeLibrary.Load(Path.Combine(Engine, Path.GetFileNameWithoutExtension(name) + ".dll"));
            };
            return a;
        };
        try { Launch(args); } catch (Exception e) { MessageBox.Show(e.GetBaseException().Message, "Blip"); Environment.ExitCode = 1; }
    }
    [MethodImpl(MethodImplOptions.NoInlining)] static void Launch(string[] args) { new Application().Run(new Main(args)); }
}
record BlipFilterOptions(bool[] Flags, int Style, int Delay, bool Live);
public partial class Main : Window
{
    readonly WebView2 web = new();
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr h, int index, IntPtr value);
    BlipFilterOptions filter = new(Enumerable.Repeat(true, 6).ToArray(), 0, 500, false);
    bool[] on => filter.Flags; int style => filter.Style; int delay => filter.Delay; bool live => filter.Live;
    string input; CancellationTokenSource operation;
    bool Locked => operation != null;
    static readonly string[] ids = { "secrets", "passwords", "financial", "personal", "qr", "street" };
    public Main(string[] args)
    {
        var launch = args;
        headless = launch.Contains("--headless");
        headlessLive = headless && launch.Contains("live");
        Title = "Blip"; Width = 1020; Height = 662; MinWidth = 810; MinHeight = 566; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        WindowStyle = WindowStyle.None; WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(5), GlassFrameThickness = new Thickness(0), UseAeroCaptionButtons = false });
#if !CHECKUI
        args = Array.Empty<string>();
#endif
        if (args.Length == 0 || args[0] != "--verify-ui") args = Array.Empty<string>();
        if (args.Length > 0) { ShowInTaskbar = false; WindowStartupLocation = WindowStartupLocation.Manual; Left = -22000; Top = -22000; }
        if (headlessLive) { ShowInTaskbar = false; WindowState = WindowState.Minimized; }
#if CHECKUI
        if (args.Length > 0 && File.Exists("onscreen.flag"))
        {
            var at = File.ReadAllText("onscreen.flag").Trim().Split(',');
            ShowInTaskbar = true; Title = "BlipCheck";
            if (at.Length >= 2) { Left = double.Parse(at[0]); Top = double.Parse(at[1]); }
        }
#endif
        Background = System.Windows.Media.Brushes.Black;
        web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 10, 10, 10);
        var root = new Grid();
        root.Children.Add(web);
        root.Children.Add(BuildLiveView());
        Content = root; web.CreationProperties = new CoreWebView2CreationProperties { UserDataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Made23.Blip", headless ? "CompanionView-headless-" + Environment.ProcessId : "CompanionView") };
        // The window must never maximize from any UI, keyboard or OS path.
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            var style = GetWindowLongPtr(h, -16).ToInt64();
            SetWindowLongPtr(h, -16, (IntPtr)(style & ~0x00010000L));
            var source = HwndSource.FromHwnd(h);
            source?.AddHook((IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
            {
                long wp = wParam.ToInt64();
                if (msg == 0x0112 && (wp & 0xFFF0) == 0xF030) handled = true; // WM_SYSCOMMAND SC_MAXIMIZE
                if (msg == 0x00A3 && (wp & 0xFFFF) == 2) handled = true;       // WM_NCLBUTTONDBLCLK HTCAPTION
                return IntPtr.Zero;
            });
        };
        StateChanged += (_, _) => { if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal; };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Escape || !Locked) return;
            if (liveCover) { ExitCover(); e.Handled = true; }
            else { operation?.Cancel(); e.Handled = true; }
        };
        Closing += (_, e) => { if (Locked) { operation.Cancel(); e.Cancel = true; closeSoon = true; } }; Closed += (_, _) => web.Dispose();
        Loaded += async (_, _) =>
        {
            try
            {
                if (headlessLive)
                {
                    // Standalone screen-protection process: no WebView2, no preview UI to load.
                    modelReady = Task.Run(() => { try { _ = Detector.Value; } catch (Exception) {/* reported when live starts */} });
                    await ApplyCommand(launch);
                    await modelReady;
                    choices = Discover();
                    var src = choices.Find(x => x.Device != null && x.Primary) ?? choices.Find(x => x.Device != null);
                    if (src == null) throw new Exception("No display available for headless live protection.");
                    await StartLive(src.Key);
                    try { Close(); } catch { }
                    try { Application.Current?.Shutdown(); } catch { }
                    return;
                }
                await web.EnsureCoreWebView2Async();
                var c = web.CoreWebView2;
                c.Settings.AreDefaultContextMenusEnabled = false; c.Settings.AreDevToolsEnabled = false; c.Settings.IsZoomControlEnabled = false; c.Settings.AreBrowserAcceleratorKeysEnabled = false;
                c.Settings.IsNonClientRegionSupportEnabled = true; c.Settings.AreHostObjectsAllowed = false; c.Settings.IsStatusBarEnabled = false;
                c.NavigationStarting += (_, e) => { if (e.Uri != "about:blank" && !e.Uri.StartsWith("data:text/html")) e.Cancel = true; };
                c.NewWindowRequested += (_, e) => e.Handled = true;
                AttachPlayer(c); c.WebMessageReceived += Receive;
                using var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("index.html"));
                var ready = new TaskCompletionSource(); c.NavigationCompleted += (_, e) => ready.TrySetResult();
                c.NavigateToString(reader.ReadToEnd()); await ready.Task;
                // Start the local model after the first paint. File loading does not wait to show the player.
                modelReady = Task.Run(() => { try { _ = Detector.Value; } catch (Exception) {/* Open reports the original initialization error. */} });
#if CHECKUI
    if(args.Length>0){await Verify(args);Close();return;}
#endif
                await ApplyCommand(launch);
            }
            catch (Exception e)
            {
                if (headless)
                {
                    try { Directory.CreateDirectory(RuntimeStore.Root); File.WriteAllText(Path.Combine(RuntimeStore.Root, "headless-error.log"), e.ToString()); } catch { }
                    Environment.ExitCode = 1;
                    try { Application.Current?.Shutdown(); } catch { }
                    return;
                }
                if (args.Length > 0) { File.WriteAllText("error.log", e.ToString()); Environment.ExitCode = 1; }
                else MessageBox.Show(e.GetBaseException().Message, "Blip");
                Close();
            }
        };
    }
    Task modelReady = Task.CompletedTask;
    readonly bool headless, headlessLive;
    bool closeSoon, picking;
    string saved;
    string Pick(bool save)
    {
#if CHECKUI
  if(testPick!=null)return testPick(save);
#endif
        if (!save)
        {
            var open = new Microsoft.Win32.OpenFileDialog { Title = "Choose a video", Filter = "Video|*.mp4;*.mov;*.webm;*.avi;*.mkv;*.m4v" };
            return open.ShowDialog(this) == true ? open.FileName : null;
        }
        var dialog = new Microsoft.Win32.SaveFileDialog { Title = "Export protected MP4", Filter = "MP4 video|*.mp4", InitialDirectory = Path.GetDirectoryName(input), FileName = Path.GetFileNameWithoutExtension(input) + "-blip.mp4", DefaultExt = ".mp4", AddExtension = true, OverwritePrompt = true };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }
    async Task<string> Choose(bool save)
    {
        picking = true;
        try
        {
            // A native dialog runs a nested message loop. Return from WebView2's callback before it opens.
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            return IsLoaded ? Pick(save) : null;
        }
        finally { picking = false; }
    }
    void Post(string type, object value = null) { if (IsLoaded && web.CoreWebView2 != null) web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { type, value })); }
    void Say(string text) => Post("notice", text);
    void Fail(Exception e) { if (commandExport) Environment.ExitCode = 1; if (operation?.IsCancellationRequested == true) return; var s = e.GetBaseException().Message; Say(s.Length > 148 ? "Unable to process video. Check the local SDK and FFmpeg." : s); }
    void EndJob() { operation?.Dispose(); operation = null; Post("busy", false); if (closeSoon) Close(); }
    static string EncodeJpeg(BitmapSource img)
    {
        var jpg = new JpegBitmapEncoder { QualityLevel = 88 }; jpg.Frames.Add(BitmapFrame.Create(img));
        using var mem = new MemoryStream(); jpg.Save(mem); return Convert.ToBase64String(mem.GetBuffer(), 0, (int)mem.Length);
    }
    void Send(BitmapSource img, string kind = "picture") => Post(kind, EncodeJpeg(img));
    async void Receive(object sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            if (e.Source != "about:blank") return;
            using var doc = JsonDocument.Parse(e.WebMessageAsJson); var msg = doc.RootElement; string name = msg.GetProperty("name").GetString();
            switch (name)
            {
                case "close": Close(); return;
                case "reveal":
                    if (saved == null || !File.Exists(saved)) { Say("File moved or removed."); return; }
                    var explorer = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = false };
                    explorer.Arguments = "/select,\"" + saved + "\""; Process.Start(explorer); return;
                case "min": WindowState = WindowState.Minimized; return;
                case "stop": operation?.Cancel(); return;
                case "copy":
                    LaunchHeadless(); Post("headless"); return;
            }
            if (Locked || picking) return;
            if (name == "change")
            {
                if (live && !msg.GetProperty("live").GetBoolean()) { originalUri = null; ForgetSources(); }
                filter = new(msg.GetProperty("flags").Deserialize<bool[]>(), msg.GetProperty("style").GetInt32(), msg.GetProperty("live").GetBoolean() ? (msg.GetProperty("delay").GetInt32() == 300 ? 300 : 0) : 500, msg.GetProperty("live").GetBoolean());
                if (!live && first != null) { if (originalUri == null) LoadVideo(false); Post("title", Path.GetFileName(input)); Send(Photo(first, on, style)); }
                return;
            }
            if (name == "clear") { first = null; input = null; originalUri = exportUri = null; return; }
            if (name == "drop" && !live && e.AdditionalObjects.FirstOrDefault() is CoreWebView2File f) { await Open(f.Path); return; }
            if (name == "run" && !on.Any(v => v)) { Say("Choose what to hide."); return; }
            if (name == "sources" && live) { await ListSources(); return; }
            if (name == "run" && live) { await StartLive(msg.GetProperty("source").GetString()); return; }
            if (name == "open" || name == "run" && input == null)
            {
                var path = await Choose(false);
                if (path == null) return;
                await Open(path);
                if (name == "open" || input == null || !IsLoaded || closeSoon) return;
            }
            if (name == "run") await Export();
        }
        catch (Exception ex) { Fail(ex); }
    }
    async Task Open(string path)
    {
        if (!File.Exists(path) || !new[] { ".mp4", ".mov", ".webm", ".mkv", ".m4v", ".avi" }.Contains(Path.GetExtension(path).ToLowerInvariant())) { Say("Choose a video file."); return; }
        operation = new(); var ct = operation.Token; Post("busy", true); Post("phase", "Opening video…"); Post("reset");
        input = null; first = null; opening = path; Post("title", Path.GetFileName(path)); LoadVideo(false);
        try
        {
            (meta, first) = await Task.Run(async () =>
            {
                var m = Probe(path, ct); using var reader = Reader(path, m, true); using var stop = ct.Register(() => Kill(reader));
                var data = ReadFrame(reader.StandardOutput.BaseStream, m.W, m.H); reader.WaitForExit(); ct.ThrowIfCancellationRequested();
                if (data == null) throw new IOException("Cannot read this video.");
                await Dispatcher.InvokeAsync(() => { if (!ct.IsCancellationRequested && Locked) Post("phase", Detector.IsValueCreated ? "Scanning first frame…" : "Loading Blip…"); });
                await modelReady.WaitAsync(ct); ct.ThrowIfCancellationRequested(); Detector.Value.ResetStaticCache(); ct.ThrowIfCancellationRequested(); var frame = Analyze(data, m.W, m.H); ct.ThrowIfCancellationRequested();
                return (m, frame);
            }, ct);
            input = path; Post("title", Path.GetFileName(path)); Send(Photo(first, on, style));
        }
        catch (Exception e) { originalUri = null; Post("reset"); Fail(e); }
        finally { opening = null; EndJob(); }
    }
    async Task Export()
    {
        var dest = await Choose(true);
        if (dest == null) return;
        if (string.Equals(Path.GetFullPath(dest), Path.GetFullPath(input), StringComparison.OrdinalIgnoreCase)) { Say("Choose a different output name."); return; }
        if (!dest.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) { Say("Save the output as an MP4."); return; }
        await Write(dest);
    }
    async Task Write(string dest)
    {
        operation = new(); var ct = operation.Token; Post("busy", true); Post("phase", "Preparing export…");
        try
        {
            await Task.Run(() => Encode(input, dest, meta, delay, on, style, ct), ct);
            saved = dest; LoadVideo(true); Post("done", Path.GetFileName(dest));
        }
        catch (Exception e) { if (ct.IsCancellationRequested) Say("Export canceled."); else Fail(e); }
        finally { EndJob(); }
    }
}
