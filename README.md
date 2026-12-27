# Blip installer

Just the Windows setup UI for [Blip](https://huggingface.co/made23/Blip). The preview runs through setup without downloading or installing anything.

[Try the preview](https://github.com/eclipsev1/blip-installer/releases/latest/download/BlipSetupPreview.exe) on Windows x64 with .NET 9 Desktop Runtime.

## Run it locally

With the .NET 9 SDK installed, run `dotnet run`. To try the retry screen, run `dotnet run -- --fail`. It fails once, then lets you finish.

## Hook it up

Keep SetupWindow.xaml and SetupWindow.xaml.cs. Replace Preview.cs with your own entry point.

```cs
var window = new SetupWindow(InstallAsync);
window.ShowDialog();
if (window.OpenRequested) LaunchBlip();
```

InstallAsync takes `IProgress<Step>` and `CancellationToken` and returns a Task. Report progress from 0 to 100. Throw a short, readable error to show Try again. Cancel and Esc signal the token. Finish cleanup before returning.

The artwork and motion live in the window. No video files or web view needed.
