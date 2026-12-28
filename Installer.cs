using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using BlipSetup;
using Microsoft.Win32;
using Microsoft.Web.WebView2.Core;

namespace BlipUI;

static class Installer
{
    const string Product = "Blip Companion";
    const string Registration = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Made23.Blip.Companion";
    static readonly string Home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Blip");
    static readonly string Target = Path.Combine(Home, Product + ".exe");
    static readonly string Link = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Product + ".lnk");
    static readonly string DesktopLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Product + ".lnk");
    internal static bool IsInstalledCopy => string.Equals(Environment.ProcessPath, Target, StringComparison.OrdinalIgnoreCase);

    public static bool Dispatch(string[] args)
    {
        if (args.Contains("--uninstall") && IsInstalledCopy)
        {
            if (MessageBox.Show("Remove Blip Companion and its shortcuts? Your videos and downloaded models will stay on this PC.", Product, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                CheckClosed();
                File.Move(Target, Target + ".old", true);
                File.Delete(Link);
                File.Delete(DesktopLink);
                Registry.CurrentUser.DeleteSubKeyTree(Registration, false);
                // This process owns the image until it exits. Delete just that file afterwards.
                var path = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
                var cleanup = new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true };
                cleanup.ArgumentList.Add("-NoProfile");
                cleanup.ArgumentList.Add("-NonInteractive");
                cleanup.ArgumentList.Add("-Command");
                cleanup.ArgumentList.Add("Wait-Process -Id " + Environment.ProcessId + " -ErrorAction SilentlyContinue; Remove-Item -LiteralPath $env:BLIP_OLD_FILE -Force");
                cleanup.Environment["BLIP_OLD_FILE"] = Target + ".old";
                Process.Start(cleanup);
            }
            return true;
        }
        var name = Path.GetFileNameWithoutExtension(Environment.ProcessPath);
        if (!args.Contains("--install") && (args.Contains("--app") || name.StartsWith(Product, StringComparison.OrdinalIgnoreCase))) return false;
        var window = new SetupWindow(Install);
        window.ShowDialog();
        if (window.OpenRequested) Process.Start(new ProcessStartInfo(Target) { UseShellExecute = true, WorkingDirectory = Home });
        return true;
    }

    static void CheckClosed()
    {
        foreach (var process in Process.GetProcessesByName(Product))
        {
            using (process)
            {
                if (process.Id == Environment.ProcessId) continue;
                string exe;
                try { exe = process.MainModule?.FileName; } catch { continue; }
                if (string.Equals(exe, Target, StringComparison.OrdinalIgnoreCase)) throw new IOException("Close the installed copy of Blip and try again.");
            }
        }
    }

    static void SaveShortcut(string path)
    {
        var folder = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
        dynamic shortcut = shell.CreateShortcut(path);
        shortcut.TargetPath = Target;
        shortcut.WorkingDirectory = Home;
        shortcut.IconLocation = Target + ",0";
        shortcut.Save();
    }

    static async Task Install(IProgress<Step> progress, CancellationToken token, bool desktopShortcut)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) || !Environment.Is64BitOperatingSystem)
            throw new PlatformNotSupportedException("Blip needs 64-bit Windows 10 (2004) or newer.");
        try
        {
            if (string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString())) throw new InvalidOperationException();
        }
        catch
        {
            if (MessageBox.Show("Blip needs Microsoft Edge WebView2. Open Microsoft's download page?", Product, MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                Process.Start(new ProcessStartInfo("https://developer.microsoft.com/microsoft-edge/webview2/") { UseShellExecute = true });
            throw new InvalidOperationException("Install the WebView2 Evergreen Runtime, then try again.");
        }
        CheckClosed();
        progress.Report(new("Checking your PC", 2));
        await Task.Run(() => RuntimeStore.Install(progress, token), token);
        progress.Report(new("Installing Companion", 94));
        Directory.CreateDirectory(Home);
        var temp = Target + "." + Guid.NewGuid().ToString("N") + ".new";
        try
        {
            if (!IsInstalledCopy)
            {
                await Task.Run(() => File.Copy(Environment.ProcessPath, temp), token);
                token.ThrowIfCancellationRequested();
                CheckClosed();
                File.Move(temp, Target, true);
            }
            SaveShortcut(Link);
            if (desktopShortcut) SaveShortcut(DesktopLink);
            using var key = Registry.CurrentUser.CreateSubKey(Registration);
            key.SetValue("DisplayName", Product);
            key.SetValue("DisplayVersion", typeof(Installer).Assembly.GetName().Version.ToString(3));
            key.SetValue("DisplayIcon", Target);
            key.SetValue("InstallLocation", Home);
            key.SetValue("UninstallString", "\"" + Target + "\" --uninstall");
            key.SetValue("NoModify", 1); key.SetValue("NoRepair", 1);
            progress.Report(new("Ready", 100));
        }
        finally { File.Delete(temp); }
    }
}
