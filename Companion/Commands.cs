using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace BlipUI;

public partial class Main
{
    static readonly string[] styles = { "blur", "pixelate", "solid" };
    bool commandExport;

    string CopyCommand()
    {
        static string Quote(string value) => "'" + value.Replace("'", "''") + "'";
        var fields = string.Join(",", ids.Where((_, i) => on[i]));
        if (live)
        {
            // Separate headless process: starts a protected full-display live view without the normal UI.
            var liveCmd = "& " + Quote(Environment.ProcessPath) + " --app live --headless --hide " + Quote(fields.Length > 0 ? fields : "none") + " --style " + styles[style];
            if (delay == 300) liveCmd += " --safe"; else liveCmd += " --instant";
            return liveCmd;
        }
        var file = input ?? "input.mp4";
        var output = Path.ChangeExtension(file, null) + "-blip.mp4";
        var cli = Path.Combine(Boot.Engine ?? AppContext.BaseDirectory, "BlipCli.exe");
        var hide = new System.Collections.Generic.List<string>();
        if (on[0] || on[1]) hide.Add("secrets");
        if (on[2]) hide.Add("financial");
        if (on[3]) hide.Add("personal");
        if (on[4]) hide.Add("qr");
        if (on[5]) hide.Add("street");
        var cmd = "& " + Quote(cli) + " video " + Quote(file) + " " + Quote(output) + " --hide " + Quote(string.Join(",", hide)) + " --style " + Quote(styles[style]);
        return cmd;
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
