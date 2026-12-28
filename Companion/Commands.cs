using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace BlipUI;

public partial class Main
{
    static readonly string[] styles = { "blur", "pixelate", "solid" };
    bool commandExport;

    void LaunchHeadless()
    {
        var fields = string.Join(",", ids.Where((_, i) => on[i]));
        var psi = new System.Diagnostics.ProcessStartInfo { UseShellExecute = false, CreateNoWindow = true };
        if (live)
        {
            // Independent headless screen-protection process; closing the normal Blip window does not affect it.
            psi.FileName = Environment.ProcessPath;
            psi.ArgumentList.Add("--app"); psi.ArgumentList.Add("live"); psi.ArgumentList.Add("--headless");
            psi.ArgumentList.Add("--hide"); psi.ArgumentList.Add(fields.Length > 0 ? fields : "none");
            psi.ArgumentList.Add("--style"); psi.ArgumentList.Add(styles[style]);
            psi.ArgumentList.Add(delay == 300 ? "--safe" : "--instant");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(input) || !File.Exists(input))
            {
                Post("notice", "Open a video first."); return;
            }
            var output = Path.ChangeExtension(input, null) + "-blip.mp4";
            for (int n = 2; File.Exists(output) && n < 1000; n++) output = Path.ChangeExtension(input, null) + "-blip-" + n + ".mp4";
            var cli = Path.Combine(Boot.Engine ?? AppContext.BaseDirectory, "BlipCli.exe");
            if (!File.Exists(cli))
            {
                Post("notice", "Headless engine is not downloaded yet. Reopen Blip once, then try again."); return;
            }
            var hide = new System.Collections.Generic.List<string>();
            if (on[0] || on[1]) hide.Add("secrets");
            if (on[2]) hide.Add("financial");
            if (on[3]) hide.Add("personal");
            if (on[4]) hide.Add("qr");
            if (on[5]) hide.Add("street");
            psi.FileName = cli;
            psi.ArgumentList.Add("video"); psi.ArgumentList.Add(input); psi.ArgumentList.Add(output);
            psi.ArgumentList.Add("--hide"); psi.ArgumentList.Add(string.Join(",", hide));
            psi.ArgumentList.Add("--style"); psi.ArgumentList.Add(styles[style]);
        }
        try
        {
            System.Diagnostics.Process.Start(psi);
            if (!live) Post("notice", "Headless export started: " + Path.GetFileName(psi.ArgumentList[2]));
        }
        catch (Exception ex) { Post("notice", "Could not start headless Blip: " + ex.Message); }
    }

    async Task ApplyCommand(string[] args)
    {
        if (args.FirstOrDefault() == "--app") args = args.Skip(1).ToArray();
        if (args.Length == 0) return;
        bool streaming = args[0] == "live";
        if (!streaming && (args[0] != "blur" || args.Length < 3)) throw new ArgumentException("Use blur input.mp4 output.mp4 or live.");
        var flags = Enumerable.Repeat(true, 6).ToArray();
        int selectedStyle = 0, timing = streaming ? 0 : 500;
        for (int i = streaming ? 1 : 3; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--headless" when streaming: break;
                case "--safe" when streaming: timing = 300; break;
                case "--instant" when streaming: timing = 0; break;
                case "--hide" when i + 1 < args.Length:
                    var names = args[++i].Split(',');
                    if (names.Except(ids).Any()) throw new ArgumentException("Pick at least one valid category to hide.");
                    flags = ids.Select(id => names.Contains(id)).ToArray(); break;
                case "--style" when i + 1 < args.Length:
                    selectedStyle = Array.IndexOf(styles, args[++i]);
                    if (selectedStyle < 0) throw new ArgumentException("Choose blur, pixelate or solid.");
                    break;
                default: throw new ArgumentException("Unknown option: " + args[i]);
            }
        }
        filter = new(flags, selectedStyle, timing, streaming);
        Post("launch", new { flags, style, live, delay });
        // Live always waits for an explicit source selection and Start.
        if (streaming) return;
        commandExport = true;
        try
        {
            var source = Path.GetFullPath(args[1]);
            var output = Path.GetFullPath(args[2]);
            if (!File.Exists(source)) throw new FileNotFoundException("Choose an existing video.");
            if (File.Exists(output) || !output.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) throw new IOException("Choose a new MP4 output path.");
            await Open(source);
            if (input != null && !closeSoon) await Write(output);
            if (saved == null) Environment.ExitCode = 1;
        }
        finally { commandExport = false; }
    }
}
