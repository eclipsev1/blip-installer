using System;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;
namespace BlipUI;
public partial class Main
{
    // Expose only the file chosen by the owner or the file just saved, never its containing folder.
    const string mediaOrigin = "https://blip.localhost/";
    string originalUri, exportUri;
    void LoadVideo(bool output)
    {
        string url = mediaOrigin + Guid.NewGuid().ToString("N");
        if (output) exportUri = url; else { originalUri = url; exportUri = null; }
        Post("movie", new { url, output });
    }
    string opening;
    void AttachPlayer(CoreWebView2 core)
    {
        core.AddWebResourceRequestedFilter(mediaOrigin + "*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) =>
        {
            var req = e.Request;
            var path = req.Uri == originalUri ? (opening ?? input) : req.Uri == exportUri ? saved : null;
            var env = core.Environment;
            e.Response = env.CreateWebResourceResponse(null, 404, "Not Found", "Cache-Control: no-store");
            if (path == null || !File.Exists(path) || req.Method != "GET") return;
            try
            {
                using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                long length = file.Length;
                var type = Path.GetExtension(path).ToLowerInvariant() switch { ".webm" => "video/webm", ".mkv" => "video/x-matroska", ".avi" => "video/x-msvideo", _ => "video/mp4" };
                var range = req.Headers.Contains("Range") ? Regex.Match(req.Headers.GetHeader("Range"), @"^bytes=(\d+)-(\d*)$") : Match.Empty;
                var from = range.Success ? long.Parse(range.Groups[1].Value) : 0;
                long to = range.Success && range.Groups[2].Success && range.Groups[2].Length > 0 ? long.Parse(range.Groups[2].Value) : length - 1;
                to = Math.Min(Math.Min(to, length - 1), from + 2 * 1024 * 1024 - 1);
                if (from > to) { e.Response = env.CreateWebResourceResponse(null, 416, "Range Not Satisfiable", "Content-Range: bytes */" + length); return; }
                file.Position = from;
                var bytes = new byte[to - from + 1]; file.ReadExactly(bytes);
                bool partial = range.Success || to < length - 1;
                var headers = $"Content-Type: {type}\r\nAccept-Ranges: bytes\r\nCache-Control: no-store\r\nContent-Length: {bytes.Length}";
                if (partial) headers += $"\r\nContent-Range: bytes {from}-{to}/{length}";
                e.Response = env.CreateWebResourceResponse(new MemoryStream(bytes), partial ? 206 : 200, partial ? "Partial Content" : "OK", headers);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        };
    }
}
