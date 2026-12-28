# Blip Companion for Windows

[Download the installer](https://github.com/eclipsev1/blip-installer/releases/latest/download/BlipSetup.exe) · [Browse the app](Companion/) · [Edit the layout](Companion/index.html) · [Download source](https://github.com/eclipsev1/blip-installer/archive/refs/heads/main.zip)

Drop in a video, pick what to hide, export an MP4. Or pick a window and share the protected preview while you're live.

The Windows app and installer are **open source** under [Apache 2.0](LICENSE). The Blip model is **open weights** on [Hugging Face](https://huggingface.co/made23/Blip). The app uses the compiled Blip SDK. The SDK internals, model weights and training code live outside this repo.

![Blip Companion](companion.jpg)

## Getting started

Run setup on 64-bit Windows 10 (2004 or newer) or Windows 11. It installs for your account. Tick the box during setup if you want a desktop shortcut. Open **Blip Companion** from Start (or the shortcut).

Setup gets the engine and models from [made23/Blip](https://huggingface.co/made23/Blip). It uses FFmpeg and FFprobe on your PATH or downloads the [Windows essentials build](https://github.com/GyanD/codexffmpeg/releases/tag/8.1) if they're missing. You'll also need [WebView2](https://developer.microsoft.com/microsoft-edge/webview2/).

The Windows build is unsigned. You can check the SHA-256 on the release or build it yourself.

## If you're streaming

Pick **Live**, choose a window or display, then start protection. Blip draws the masked patches directly over the real screen in a click-through overlay and minimizes the preview window to the tray, so Discord screen share, OBS display capture, recorders and any other screen capture see your real desktop with the sensitive areas covered directly (no need to share the Blip window; use the tray icon to open Blip or stop protection). **Run headless** launches a separate headless Blip process: video exports run BlipCli in the background; live starts a separate headless screen-protection process that keeps running if you close the normal Blip window.

The covers are drawn over the display, so share the whole screen (or use OBS display capture) to include them; sharing a single other app window directly does not include the separate overlay. Instant processes the current frame. Extra Safe waits 0.3 seconds so Blip can check the next few frames too.

I'd use Solid for passwords and keys. Detection can miss things. Check the output before you share it.

## If you're editing a clip

Export looks 0.5 seconds ahead. The preview labels original playback, the masked first frame and the saved MP4. Blip copies the original audio. If MP4 can't carry that audio format, the export stops.

Videos and captures stay on your PC. Each time you open Blip, it checks Hugging Face for the latest Companion build and replaces the installed app before starting when a newer build is published. It also verifies file sizes and SHA-256 hashes against the manifest for that revision and downloads changed engine and model files right away. If the check fails, Blip uses the last verified copy. After setup you can work offline.

## Want to change the app?

For the layout, start with [index.html](Companion/index.html). The markup, styles and animations are all in that file. The C# app loads it in WebView2. Rebuild after editing it.

| What you want to change | Where to look |
| --- | --- |
| Window and UI events | [App.cs](Companion/App.cs) |
| Window picker and live preview | [Sources.cs](Companion/Sources.cs), [Live.cs](Companion/Live.cs) |
| Playback, masking and export | [Player.cs](Companion/Player.cs), [Media.cs](Companion/Media.cs) |
| PowerShell commands | [Commands.cs](Companion/Commands.cs) |
| Installer layout and animations | [SetupWindow.xaml](SetupWindow.xaml), [SetupWindow.xaml.cs](SetupWindow.xaml.cs) |
| Install, uninstall and updates | [Installer.cs](Installer.cs), [RuntimeStore.cs](Companion/RuntimeStore.cs) |

## Build it

Install the .NET 9 SDK on Windows. From PowerShell in the repo folder, run `./build.ps1`. The build fetches a pinned copy of `Made23.Blip.dll` and checks its hash.

* Run `& './bin/release-x64/Blip Companion.exe'` to try your changes directly.
* Run `./bin/BlipSetup.exe` to install your build.

Run `./test.ps1` with FFmpeg on PATH in a Windows desktop session. It makes a four-second test video and a test window, then checks the picker, export, audio, playback, cancellation and live capture.

**Run headless** launches a separate headless process using your current filters: video exports run BlipCli and write `<name>-blip.mp4` next to the input, and live starts a standalone screen-protection process that keeps running if you close the normal Blip window.

## Files

* App in `%LOCALAPPDATA%\Programs\Blip`
* Engine, models, update log and optional FFmpeg in `%LOCALAPPDATA%\Made23.Blip\Companion`
* Uninstall through Windows Settings. Your exports and cached models stay put.

Third-party runtimes and downloads keep their own licenses.
