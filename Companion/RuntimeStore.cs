using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using BlipSetup;

namespace BlipUI;

static class RuntimeStore
{
    public static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Made23.Blip", "Companion");
    static readonly string Pointer = Path.Combine(Root, "current.txt");
    static readonly HttpClient Client = new() { Timeout = TimeSpan.FromMinutes(5) };
    static readonly string[] Files = {
        "Made23.Blip.dll", "blip_text_fast.dll", "blip_pareto_core.dll",
        "Microsoft.ML.OnnxRuntime.dll", "System.Numerics.Tensors.dll",
        "dml/DirectML.dll", "dml/onnxruntime_dml.dll", "LICENSE", "THIRD_PARTY_NOTICES.txt"
    };
    static readonly string[] ExtraFiles = { "BlipCli.exe", "BlipCli.dll", "BlipCli.deps.json", "BlipCli.runtimeconfig.json" };
    record Entry(string rel, long bytes, string sha256);
    record Manifest(int schema_version, string app_name, Entry[] app_files, Entry[] models);
    static bool Valid(string id) => id != null && Regex.IsMatch(id, @"\A[0-9a-f]{40}\z");
    static string VersionDir(string id) => Path.Combine(Root, "versions", id);
    static string CurrentId() => File.Exists(Pointer) ? File.ReadAllText(Pointer).Trim() : null;

    static Entry[] Assets(Manifest m)
    {
        if (m.schema_version != 1 || m.app_name != "Blip" || m.models.Length is < 1 or > 256)
            throw new InvalidDataException("Unsupported Blip release.");
        var assets = Files.Concat(ExtraFiles).Select(name => m.app_files.Single(f => f.rel == name))
            .Concat(m.models.Select(f => f with { rel = "models/" + f.rel })).ToArray();
        foreach (var f in assets)
        {
            if (f.rel.Split('/').Any(part => !Regex.IsMatch(part, @"\A[a-zA-Z0-9_-][a-zA-Z0-9_.-]*\z") || part.EndsWith('.'))
                || !Regex.IsMatch(f.sha256, @"\A[a-fA-F0-9]{64}\z") || f.bytes < 1)
                throw new InvalidDataException("Invalid release entry.");
        }
        if (assets.Sum(f => f.bytes) > 650_000_000 || assets.Select(f => f.rel).Distinct(StringComparer.OrdinalIgnoreCase).Count() != assets.Length)
            throw new InvalidDataException("Invalid release size or file list.");
        return assets;
    }

    static bool Matches(string path, Entry file)
    {
        if (!File.Exists(path) || new FileInfo(path).Length != file.bytes) return false;
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).Equals(file.sha256, StringComparison.OrdinalIgnoreCase);
    }

    static bool Complete(string dir)
    {
        try
        {
            var manifest = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(Path.Combine(dir, "release_manifest.json")));
            if (manifest.schema_version != 1 || manifest.app_name != "Blip" || manifest.models.Length is < 1 or > 256) return false;
            // ExtraFiles (headless BlipCli) are downloaded with new versions but never invalidate an existing verified core.
            var required = Files.Select(name => manifest.app_files.Single(f => f.rel == name))
                .Concat(manifest.models.Select(f => f with { rel = "models/" + f.rel }));
            return required.All(f => Matches(Path.Combine(dir, f.rel), f));
        }
        catch { return false; }
    }
    static string Installed()
    {
        var id = CurrentId();
        if (Valid(id) && Complete(VersionDir(id))) return VersionDir(id);
        var backup = Path.Combine(Root, "previous.txt");
        if (!File.Exists(backup)) return null;
        var previous = File.ReadAllText(backup).Trim();
        return Valid(previous) && Complete(VersionDir(previous)) ? VersionDir(previous) : null;
    }

    static async Task Fetch(string url, string target, long size, string hash, Action<long> progress, CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target));
        using var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        await using var source = await response.Content.ReadAsStreamAsync(token);
        await using var dest = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var block = new byte[81920];
        long count = 0;
        int n;
        while ((n = await source.ReadAsync(block, token)) > 0)
        {
            count += n;
            if (count > size) throw new InvalidDataException("Download larger than expected.");
            digest.AppendData(block, 0, n);
            await dest.WriteAsync(block.AsMemory(0, n), token);
            progress?.Invoke(n);
        }
        if ((size != MaxZip && count != size) || !Convert.ToHexString(digest.GetHashAndReset()).Equals(hash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Checksum failed for " + Path.GetFileName(target));
    }

    static async Task<string> Refresh(Action<string, int> status, CancellationToken token)
    {
        Directory.CreateDirectory(Root);
        using var gate = new FileStream(Path.Combine(Root, "update.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        // Only remove abandoned, uniquely named staging folders created by this updater.
        foreach (var path in Directory.EnumerateDirectories(Root, "download-*"))
        {
            if (Regex.IsMatch(Path.GetFileName(path), @"\Adownload-[0-9a-f]{32}\z") && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                Directory.Delete(path, true);
        }
        status?.Invoke("Checking made23/Blip", 0);
        using var check = CancellationTokenSource.CreateLinkedTokenSource(token);
        check.CancelAfter(TimeSpan.FromSeconds(4));
        using var req = new HttpRequestMessage(HttpMethod.Get, "https://huggingface.co/api/models/made23/Blip");
        req.Headers.CacheControl = new() { NoCache = true };
        using var response = await Client.SendAsync(req, check.Token);
        response.EnsureSuccessStatusCode();
        var head = await response.Content.ReadFromJsonAsync<JsonElement>(check.Token);
        var id = head.GetProperty("sha").GetString();
        if (!Valid(id)) throw new InvalidDataException("Invalid revision.");
        var dir = VersionDir(id);
        if (!Complete(dir))
        {
            var previous = Installed();
            var url = "https://huggingface.co/made23/Blip/resolve/" + id + "/";
            var json = await Client.GetStringAsync(url + "release_manifest.json", token);
            var assets = Assets(JsonSerializer.Deserialize<Manifest>(json));
            var stage = Path.Combine(Root, "download-" + Guid.NewGuid().ToString("N"));
            try
            {
                var total = assets.Sum(f => f.bytes);
                long done = 0, percent = -1;
                void Report(long n)
                {
                    done += n;
                    if (100 * done / total != percent)
                    {
                        percent = 100 * done / total;
                        status?.Invoke("Downloading Blip", (int)percent);
                    }
                }
                foreach (var f in assets)
                {
                    token.ThrowIfCancellationRequested();
                    var target = Path.Combine(stage, f.rel);
                    if (previous != null && Matches(Path.Combine(previous, f.rel), f))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(target));
                        File.Copy(Path.Combine(previous, f.rel), target);
                        Report(f.bytes);
                    }
                    else
                    {
                        await Fetch(url + f.rel, target, f.bytes, f.sha256, Report, token);
                    }
                }
                token.ThrowIfCancellationRequested();
                File.WriteAllText(Path.Combine(stage, "release_manifest.json"), json);
                System.Reflection.AssemblyName.GetAssemblyName(Path.Combine(stage, "Made23.Blip.dll"));
                Directory.CreateDirectory(Path.GetDirectoryName(dir));
                if (Directory.Exists(dir)) Directory.Move(dir, dir + ".incomplete-" + Guid.NewGuid().ToString("N"));
                Directory.Move(stage, dir);
            }
            finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
        }
        token.ThrowIfCancellationRequested();
        if (CurrentId() != id)
        {
            if (Valid(CurrentId()) && Complete(VersionDir(CurrentId()))) File.Copy(Pointer, Path.Combine(Root, "previous.txt"), true);
            File.WriteAllText(Pointer + ".new", id);
            File.Move(Pointer + ".new", Pointer, true);
        }
        return dir;
    }

    const long MaxZip = 180_000_000;
    static string ToolPath(string tool)
    {
        foreach (var dir in new[] { Path.Combine(Root, "ffmpeg-8.1") }.Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')))
        {
            var clean = dir.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(clean)) continue;
            var exe = Path.Combine(clean, tool + ".exe");
            if (File.Exists(exe)) return exe;
        }
        return null;
    }
    public static string Tool(string name) => ToolPath(name) ?? throw new IOException("Restart Blip to install FFmpeg.");
    static async Task Tools(Action<string, int> status, CancellationToken token)
    {
        status("Downloading FFmpeg", 0);
        Directory.CreateDirectory(Root);
        long bytes = 0; int last = 0;
        var temp = Path.Combine(Root, Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            await Fetch("https://github.com/GyanD/codexffmpeg/releases/download/8.1/ffmpeg-8.1-essentials_build.zip", temp, MaxZip,
              "8748283D821613D930B0E7BE685AAA9DF4CA6F0AD4D0C42FD02622B3623463C6", n => { bytes += n; int percent = (int)(bytes * 100 / MaxZip); if (percent > last) status("Downloading FFmpeg", last = percent); }, token);
            using var zip = ZipFile.OpenRead(temp);
            var dir = Directory.CreateDirectory(Path.Combine(Root, "ffmpeg-8.1")).FullName;
            foreach (var name in new[] { "ffmpeg.exe", "ffprobe.exe" })
            {
                var path = Path.Combine(dir, name);
                zip.Entries.Single(x => x.FullName.EndsWith("/bin/" + name)).ExtractToFile(path + ".new", true);
                File.Move(path + ".new", path, true);
            }
        }
        finally { File.Delete(temp); }
    }

    static bool MissingTools => ToolPath("ffmpeg") == null || ToolPath("ffprobe") == null;

    public static async Task<string> Install(IProgress<Step> progress, CancellationToken token)
    {
        bool tools = MissingTools;
        var dir = await Refresh((s, n) => progress.Report(new(s, 4 + n * (tools ? .53 : .87))), token);
        if (tools) await Tools((s, n) => progress.Report(new(s, 58 + n * .34)), token);
        return dir;
    }

    public static string Prepare()
    {
        var custom = Environment.GetEnvironmentVariable("BLIP_ENGINE_DIR");
        if (!string.IsNullOrWhiteSpace(custom)) return Path.GetFullPath(custom);
        var installed = Installed();
        if (installed == null || MissingTools)
        {
            var dialog = new SetupWindow(async (progress, token, _) =>
            {
                installed = await Task.Run(() => Install(progress, token), token);
                progress.Report(new("Ready", 100));
            }, showDesktopShortcutOption: false);
            dialog.ShowDialog();
            return dialog.OpenRequested ? installed : null;
        }
        // Resolve the engine before any SDK assemblies are loaded.
        var log = Path.Combine(Root, "update.log");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            var latest = Task.Run(() => Refresh(null, timeout.Token)).GetAwaiter().GetResult();
            var changed = latest != installed;
            installed = latest;
            File.WriteAllText(log, changed ? "Updated to " + Path.GetFileName(latest) : "Up to date");
        }
        catch (Exception e)
        {
            try { File.WriteAllText(log, "Using installed version. " + e.Message); } catch { }
        }
        return installed;
    }
}
