using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace BlipUI;

/// <summary>
/// On launch of the installed Companion, check Hugging Face for the latest Companion build and
/// replace the installed exe before starting the UI. Shortcut clicks therefore always run the
/// latest published build (all older builds keep using the last verified installed copy offline).
/// </summary>
static class CompanionUpdater
{
    const string DefaultManifestUrl =
        "https://huggingface.co/made23/Blip/resolve/main/companion/companion_manifest.json";
    const long MaxBytes = 250_000_000;
    static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Made23.Blip", "Companion");
    static readonly string LogPath = Path.Combine(Root, "companion-update.log");

    static void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(Root);
            File.AppendAllText(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + message + Environment.NewLine);
        }
        catch { }
    }

    static string Sha256File(string path)
    {
        using var sha = SHA256.Create();
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
    }

    static Version Normalize(string text)
    {
        if (!Version.TryParse(text, out var v)) return null;
        return new Version(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
    }

    /// <summary>Returns true when this process should exit immediately because a freshly updated copy is being started.</summary>
    public static bool TryUpdateAndRestart(string targetPath)
    {
        try
        {
            string currentHash = Sha256File(targetPath);
            string manifestUrl = Environment.GetEnvironmentVariable("BLIP_COMPANION_MANIFEST_URL");
            if (string.IsNullOrWhiteSpace(manifestUrl)) manifestUrl = DefaultManifestUrl;
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            client.DefaultRequestHeaders.CacheControl = new() { NoCache = true };
            string json = client.GetStringAsync(manifestUrl).GetAwaiter().GetResult();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("schema_version", out var schema) || schema.GetInt32() != 1) return false;
            string version = root.TryGetProperty("version", out var vEl) ? vEl.GetString() ?? "" : "";
            string file = root.TryGetProperty("file", out var fEl) ? fEl.GetString() ?? "" : "";
            string wantedHash = (root.TryGetProperty("sha256", out var hEl) ? hEl.GetString() ?? "" : "").Trim().ToLowerInvariant();
            long bytes = root.TryGetProperty("bytes", out var bEl) && bEl.TryGetInt64(out var b) ? b : 0;
            if (string.IsNullOrWhiteSpace(file) || wantedHash.Length != 64 || bytes <= 0 || bytes > MaxBytes) return false;
            if (string.Equals(currentHash, wantedHash, StringComparison.OrdinalIgnoreCase))
            {
                Log("up to date " + version);
                return false;
            }
            Version currentVer = Normalize(typeof(Installer).Assembly.GetName().Version?.ToString() ?? "");
            Version remoteVer = Normalize(version);
            if (currentVer != null && remoteVer != null && remoteVer < currentVer)
            {
                Log("installed " + currentVer + " newer than HF " + remoteVer + "; keeping installed");
                return false;
            }
            string baseUrl = manifestUrl.Substring(0, manifestUrl.LastIndexOf('/') + 1);
            string fileUrl = baseUrl + file.Replace(" ", "%20");
            Directory.CreateDirectory(Root);
            string temp = Path.Combine(Root, "companion-" + Guid.NewGuid().ToString("N") + ".new");
            try
            {
                using var dl = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
                using var resp = dl.GetAsync(fileUrl, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
                resp.EnsureSuccessStatusCode();
                if (resp.Content.Headers.ContentLength is long cl && (cl <= 0 || cl > MaxBytes))
                    throw new InvalidDataException("Unexpected Companion download size.");
                using (var input = resp.Content.ReadAsStream())
                using (var output = File.Create(temp))
                using (var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5)))
                    input.CopyToAsync(output, cts.Token).GetAwaiter().GetResult();
                var fi = new FileInfo(temp);
                if (fi.Length != bytes) throw new InvalidDataException("Companion download size mismatch.");
                if (!string.Equals(Sha256File(temp), wantedHash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Companion download SHA-256 mismatch.");
                string cwd = Path.GetDirectoryName(targetPath) ?? Root;
                string ps = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
                var psi = new ProcessStartInfo(ps) { UseShellExecute = false, CreateNoWindow = true };
                psi.ArgumentList.Add("-NoProfile");
                psi.ArgumentList.Add("-NonInteractive");
                psi.ArgumentList.Add("-WindowStyle");
                psi.ArgumentList.Add("Hidden");
                psi.ArgumentList.Add("-Command");
                psi.ArgumentList.Add(
                    "$ErrorActionPreference='SilentlyContinue'; " +
                    "$p=Get-Process -Id $env:BLIP_UPD_PID -ErrorAction SilentlyContinue; " +
                    "if($p){ try { [void]$p.WaitForExit(15000) } catch {} }; " +
                    "$ok=$false; for($i=0;$i -lt 40;$i++){ try { Copy-Item -LiteralPath $env:BLIP_UPD_TMP -Destination $env:BLIP_UPD_TARGET -Force -ErrorAction Stop; $ok=$true; break } catch { Start-Sleep -Milliseconds 250 } }; " +
                    "Remove-Item -LiteralPath $env:BLIP_UPD_TMP -Force -ErrorAction SilentlyContinue; " +
                    "if($ok){ Start-Process -FilePath $env:BLIP_UPD_TARGET -WorkingDirectory $env:BLIP_UPD_CWD }");
                psi.Environment["BLIP_UPD_PID"] = Environment.ProcessId.ToString();
                psi.Environment["BLIP_UPD_TMP"] = temp;
                psi.Environment["BLIP_UPD_TARGET"] = targetPath;
                psi.Environment["BLIP_UPD_CWD"] = cwd;
                Process.Start(psi);
                Log("downloaded " + version + " -> " + wantedHash + "; restarting via helper");
                return true;
            }
            catch
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                throw;
            }
        }
        catch (Exception ex)
        {
            Log("update check failed; starting installed copy: " + ex.GetBaseException().Message);
            return false;
        }
    }
}
