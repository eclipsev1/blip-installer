# Blip Companion for Windows

[Download the installer](https://github.com/eclipsev1/blip-installer/releases/latest/download/BlipSetup.exe) · [Browse the app](Companion/) · [Edit the layout](Companion/index.html) · [Download source](https://github.com/eclipsev1/blip-installer/archive/refs/heads/main.zip)

Mask videos and live screen shares on your PC. Blip Companion runs the local Blip engine; nothing is uploaded.

The Windows app and installer are **open source** under [Apache 2.0](LICENSE). The Blip model is **open weights** on [Hugging Face](https://huggingface.co/made23/Blip). The app uses the compiled Blip SDK. The SDK internals, model weights and training code live outside this repo.

![Blip Companion](companion.jpg)

## Getting started

Run setup on 64-bit Windows 10 (2004 or newer) or Windows 11. It installs for your account. Tick the box during setup if you want a desktop shortcut. Open **Blip Companion** from Start (or the shortcut).

Setup gets the engine and models from [made23/Blip](https://huggingface.co/made23/Blip). It uses FFmpeg and FFprobe on your PATH or downloads the [Windows essentials build](https://github.com/GyanD/codexffmpeg/releases/tag/8.1) if they're missing. You'll also need [WebView2](https://developer.microsoft.com/microsoft-edge/webview2/).

The Windows build is unsigned. You can check the SHA-256 on the release or build it yourself.

## What this build does

- **Live screen protection** covers sensitive text on your screen in real time with click-through masked patches, so whole-display capture in screen-sharing and recording tools records the masked view. Choose **Live**, pick a display or window, and press **Start live protection**. The preview window moves to the system tray; use the tray icon to open Blip or stop protection. Detection runs on a bounded 1280×720 copy at about 20 frames per second and only changed patches are redrawn over the screen.
- **Video export** drops in a video, lets you pick what to hide, and exports a protected MP4.
- **Run headless** launches an independent process: video export uses `BlipCli`; Live launches a separate `--app live --headless` process.

Live covers work when the shared surface is the whole display, because the covers are drawn on the desktop itself. A direct single-window share of another app captures only that app's surface, not the topmost covers; share the whole display (or use a recorder that masks captured frames, such as SnapRec with its bundled `BlipPipe.exe` and Blip engine) when you need single-window masking.

Detection can miss things. Check the shared view or exported file before you share it. I'd use Solid for passwords and keys.

## If you're editing a clip

Export looks 0.5 seconds ahead. The preview labels original playback, the masked first frame and the saved MP4. Blip copies the original audio. If MP4 can't carry that audio format, the export stops.

Videos, captures and frames stay on your PC. Each time you open Blip, it checks Hugging Face for the latest Companion build and replaces the installed app before starting when a newer build is published. It also verifies file sizes and SHA-256 hashes against the manifest for that revision and downloads changed engine and model files right away. If the check fails, Blip uses the last verified copy. After setup you can work offline.

## Want to change the app?

For the layout, start with [index.html](Companion/index.html). The markup, styles and animations are all in that file. The C# app loads it in WebView2. Rebuild after editing it.

| What you want to change | Where to look |
| --- | --- |
| Window and UI events | [App.cs](Companion/App.cs) |
| Live capture, detection and overlay | [Live.cs](Companion/Live.cs), [LivePipeline.cs](Companion/LivePipeline.cs), [ScreenOverlay.cs](Companion/ScreenOverlay.cs), [LiveView.cs](Companion/LiveView.cs) |
| Playback, masking and export | [Player.cs](Companion/Player.cs), [Media.cs](Companion/Media.cs) |
| PowerShell commands | [Commands.cs](Companion/Commands.cs) |
| Installer layout and animations | [SetupWindow.xaml](SetupWindow.xaml), [SetupWindow.xaml.cs](SetupWindow.xaml.cs) |
| Install, uninstall and updates | [Installer.cs](Installer.cs), [RuntimeStore.cs](Companion/RuntimeStore.cs) |

## Build it

Install the .NET 9 SDK on Windows. From PowerShell in the repo folder, run `./build.ps1`. The build fetches a pinned copy of `Made23.Blip.dll` and checks its hash.

* Run `& './bin/release-x64/Blip Companion.exe'` to try your changes directly.
* Run `./bin/BlipSetup.exe` to install your build.

Run `./test.ps1` with FFmpeg on PATH in a Windows desktop session. It makes a four-second test video and an offscreen test window, then checks the export flow, audio, playback, maximize refusal and live protection on the test window (no desktop overlay is created by the test build).

**Run headless** launches `BlipCli` with your current filters and writes `<name>-blip.mp4` next to the input video. In Live mode it launches a separate `--app live --headless` process.

## Files

* App in `%LOCALAPPDATA%\Programs\Blip`
* Engine, models, update log and optional FFmpeg in `%LOCALAPPDATA%\Made23.Blip\Companion`
* Uninstall through Windows Settings. Your exports and cached models stay put.

Third-party runtimes and downloads keep their own licenses.
