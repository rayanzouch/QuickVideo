# QuickVideo

A small screen recorder for Windows and macOS.

I needed a quick way to record my screen for 10 seconds, maybe 15 at most. I wanted to do it with one keyboard shortcut and keep my PC running smoothly, even in the middle of a game. So I built my own recorder.

Press **Ctrl + Shift + R** to start recording your main screen. Press it again to save an MP4. If you want it to stop on its own, set the time limit to 15 seconds. You can turn on system audio and the mic separately.

QuickVideo only captures when you ask it to. On Windows, the recording process exits as soon as the clip is saved.

## Try it

**Windows 10/11 x64** · Run these commands in PowerShell from the project folder. On first launch, click **Activer le raccourci**. The UI is in French.

```powershell
.\windows\build.ps1
.\build\QuickVideo.exe
```

**macOS 15+** · Build with Xcode 16 or newer.

```sh
bash macos/build.sh
open build/QuickVideo.app
```

This is an early preview. The Windows encoder passed [synthetic tests](BENCHMARKS.md). I still need to test real desktop and game recordings on both platforms.

[Settings and build notes](GUIDE.md)
