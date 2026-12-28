# Blip for Windows

[Download BlipSetup.exe](https://github.com/eclipsev1/blip-installer/releases/latest/download/BlipSetup.exe)

Drop in a video, pick what to hide, export an MP4. Or pick a window and share the protected preview while you're live.

![Blip Companion](companion.jpg)

## Getting started

Run setup on 64-bit Windows 10 (2004 or newer) or Windows 11. It installs for your account. Open **Blip Companion** from Start.

Setup gets the engine and models from [made23/Blip](https://huggingface.co/made23/Blip). It uses FFmpeg and FFprobe on your PATH or downloads the [Windows essentials build](https://github.com/GyanD/codexffmpeg/releases/tag/8.1) if they're missing. You'll also need [WebView2](https://developer.microsoft.com/microsoft-edge/webview2/).

The Windows build is unsigned. You can check the SHA-256 on the release or build it yourself.

## If you're streaming

Pick **Live**, choose a window or display, then start protection. **Share the Blip window.** Your actual desktop stays unchanged. If you share the original window, people will see the original.

Double-click the preview to fill the window. Esc brings the controls back. Instant processes the current frame. Extra Safe waits 0.3 seconds so Blip can check the next few frames too.

I'd use Solid for passwords and keys. Detection can miss things. Check the output before you share it.

## If you're editing a clip

Export looks 0.5 seconds ahead. The preview labels original playback, the masked first frame and the saved MP4. Blip copies the original audio. If MP4 can't carry that audio format, the export stops.

Videos and captures stay on your PC. Blip checks Hugging Face on launch and verifies file sizes and SHA-256 hashes against the manifest for that revision. New engine and model files kick in next launch. After setup you can work offline.

For a new Companion UI build, close Blip and run the latest installer again.

## Building it

Install the .NET 9 SDK. From PowerShell, run `./build.ps1`. The build fetches a pinned copy of the SDK assembly and checks its hash. The installer lands in `bin/BlipSetup.exe`.

Run `./test.ps1` with FFmpeg on PATH in a Windows desktop session. It makes a four-second test video and a test window, then checks the picker, export, audio, playback, cancellation and live capture.

**Copy CLI** copies a PowerShell command with your current filters. For Live, you still choose the source and click Start.

## Files

* App in `%LOCALAPPDATA%\Programs\Blip`
* Engine, models, update log and optional FFmpeg in `%LOCALAPPDATA%\Made23.Blip\Companion`
* Uninstall through Windows Settings. Your exports and cached models stay put.

Apache 2.0 for this repo. Third-party runtimes and downloads keep their own licenses.
