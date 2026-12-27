# QuickVideo guide

## Using QuickVideo

**Windows** — Run `QuickVideo.exe`. Select **Activer le raccourci** on first launch. Left-click the tray icon or use the shortcut to start and stop. Right-click for settings, your clips and the last native recording’s performance report. The red square indicates the recording session is active or starting. Wait for the save notification before moving the file.

**Mac** — Launch `QuickVideo.app` and use the menu bar icon. On the first recording request, allow screen recording in System Settings. Restart the app if macOS asks. Microphone permission is requested only when enabled. The shortcut can be changed in the menu if a browser or another app already owns it.

- Clips go to the QuickVideo folder under Videos on Windows or Movies on macOS. You can choose another destination.
- Audio from the computer and microphone are separate switches, both off by default. Clipboard copying is also off by default.
- Set the duration to 0 for manual stop or enter a limit in seconds. You can stop early.
- Try 30 fps for desktop tasks and 60 fps for fast motion. Aspect ratio is preserved. The output fits within 1920 × 1080 without upscaling.
- The whole main display is visible, including other apps and notifications. Use windowed or borderless mode if a game blocks exclusive fullscreen capture. Protected media may appear black.
- A file ending in `.partial.mp4` has not been finalized. An interrupted recording may be incomplete.

## Building locally

### Windows

Use a 64-bit PowerShell session on Windows with .NET Framework 4.8 and the system WinRT metadata. No extra NuGet packages or development SDK are needed on the tested machine.

```powershell
.\windows\build.ps1
.\build\QuickVideo.exe
```

The native mode uses the Windows media stack with hardware acceleration requested. The OS and driver select the implementation. Hardware encoding is not guaranteed. Windows N editions need media components. No GPU vendor is hard-coded into native mode.

The optional FFmpeg modes use a separately installed full Windows build of FFmpeg 8 with Desktop Duplication and either NVENC or libx264. They capture DXGI output 0, which can differ from the main monitor. Select one explicitly in settings. Place a trusted `ffmpeg.exe` beside QuickVideo or install it on PATH. The release archive contains no FFmpeg binary.

### macOS

Use macOS 15 or newer with Xcode 16 or newer and its command line tools.

```sh
bash macos/build.sh
open build/QuickVideo.app
```

The script compiles both CPU architectures and creates an ad-hoc signed app and a zip under `build/`. This is a local development signature. No Developer ID or notarization is included.

## What runs during capture

On Windows the tray starts a separate worker only when a recording is requested. Its first frame, CPU time, memory peak and late frames are reported locally. The worker exits when recording finishes. Its GPU surface pool grows on demand, up to 16 surfaces, and only reuses a surface after the media pipeline releases it. Slow encoders can cause skipped updates. The worker keeps elapsed time instead of queuing an unlimited backlog. Audio delivery is asynchronous so that the video clock can run at 60 fps even when PCM arrives in 20 ms blocks.

On macOS the app creates a three-frame ScreenCaptureKit queue on demand and records with the system writer. A recording only receives its final filename after the completion callback. Both implementations read the same defaults and state transitions from `shared/policy.json`.

QuickVideo has no built-in upload, analytics service or account. The selected destination and system clipboard may be synchronized by other software. Settings live in `%LOCALAPPDATA%\QuickVideo` on Windows and UserDefaults on macOS.
